using System.Globalization;
using Kupro.Api.Data;
using Kupro.Api.Features.Voice;
using Kupro.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kupro.Tests.Voice;

/// <summary>
/// Task 048, model mode: the corpus against a real chat model through the same <c>OpenAiVoiceInterpreter</c> production
/// uses. Skipped unless <c>KUPRO_VOICE_EVAL_ENDPOINT</c>, <c>_KEY</c> and <c>_MODEL</c> are set (optional: <c>_READER</c>, a
/// <see cref="VoiceReaderMode"/>, default Model; <c>_REASONING</c>, default none, <c>unset</c> sends no field; <c>_TAG</c> to run one tag;
/// <c>_SAMPLE</c> for about that many cases; <c>_EURO_IN</c> and <c>_EURO_OUT</c>, € per million tokens, for a model other than the default). Run it with <c>scripts/voice-eval.ps1</c>. Writes <c>artifacts/voice-eval/&lt;date&gt;-&lt;model&gt;.md</c>; it asserts nothing, it measures.
/// Targets (task 048 §2): ≥ 97 % exact, ≥ 95 % per language, 100 % negatives, p95 under 3 s.
/// </summary>
public sealed class VoiceModelEvalTests(PostgresFixture postgres) : ApiTestBase(postgres, Settings)
{
    // ADR-013 rates for the default extraction model (src/Kupro.AppHost/MeetingAgent.cs).
    private const string DefaultModel = "deepseek-v4.1-flash";
    private const decimal DefaultEuroIn = 0.6m;
    private const decimal DefaultEuroOut = 1.8m;

    private static string? Env(string name) => Environment.GetEnvironmentVariable("KUPRO_VOICE_EVAL_" + name) is { Length: > 0 } v ? v : null;

    // Another model's rates are not known here: without _EURO_IN and _EURO_OUT the report gives tokens, not €.
    private static (decimal In, decimal Out)? Rates =>
        decimal.TryParse(Env("EURO_IN"), CultureInfo.InvariantCulture, out var i) && decimal.TryParse(Env("EURO_OUT"), CultureInfo.InvariantCulture, out var o) ? (i, o)
        : Env("MODEL")?.StartsWith(DefaultModel, StringComparison.Ordinal) == true ? (DefaultEuroIn, DefaultEuroOut)
        : null;

    private static string Reasoning => Env("REASONING") ?? "none";

    private static string Reader => Env("READER") ?? nameof(VoiceReaderMode.Model);

    private static Dictionary<string, string?> Settings => new()
    {
        ["MeetingAgent:Extraction:Endpoint"] = Env("ENDPOINT"),
        ["MeetingAgent:Extraction:Model"] = Env("MODEL"),
        ["MeetingAgent:Extraction:ApiKey"] = Env("KEY"),
        // Set on the route too, so the field is sent: without it the model thinks at its own default.
        ["MeetingAgent:Extraction:ReasoningEffort"] = Reasoning == "unset" ? null : Reasoning,
        ["Voice:ReasoningEffort"] = Reasoning,
        ["Voice:Reader"] = Reader,
        ["MeetingAgent:Extraction:EuroPerMillionInputTokens"] = DefaultEuroIn.ToString(CultureInfo.InvariantCulture),
        ["MeetingAgent:Extraction:EuroPerMillionOutputTokens"] = DefaultEuroOut.ToString(CultureInfo.InvariantCulture),
        ["MeetingAgent:Budget:HoursPerSeat"] = "100000",
        ["MeetingAgent:Budget:EuroPerHour"] = "1",
    };

    [Fact]
    public async Task The_model_reads_the_corpus()
    {
        if (Env("ENDPOINT") is null || Env("KEY") is null || Env("MODEL") is null)
        {
            Assert.Skip("Set KUPRO_VOICE_EVAL_ENDPOINT, _KEY and _MODEL to run the voice eval against a real model.");
        }

        var corpus = VoiceEval.Corpus().Where(c => Env("TAG") is not { } tag || c.Has(tag)).ToList();
        if (Env("SAMPLE") is { } sample && int.TryParse(sample, CultureInfo.InvariantCulture, out var size) && size < corpus.Count)
        {
            // Every n-th case plus every `model` case: a cheap run that still covers each area.
            var step = corpus.Count / size;
            corpus = corpus.Where((c, i) => i % step == 0 || c.Has("model")).ToList();
        }
        var (client, slug) = await VoiceEval.SeedAsync(Factory, Ct);

        var results = await VoiceEval.RunAsync(client, slug, corpus, Ct);

        await using var scope = Factory.Services.CreateAsyncScope();
        await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>().CreateDbContextAsync(Ct);
        // No request workspace in a test: read past the tenant filter, matching on the slug.
        var usage = await db.MeetingUsage.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking()
            .Where(u => db.Workspaces.Any(w => w.Id == u.WorkspaceId && w.Slug == slug))
            .GroupBy(_ => 1).Select(g => new { In = g.Sum(u => u.InputTokens), Out = g.Sum(u => u.OutputTokens) }).SingleOrDefaultAsync(Ct);
        var tokensIn = usage?.In ?? 0;
        var tokensOut = usage?.Out ?? 0;
        var model = Reader == nameof(VoiceReaderMode.Offline) ? "offline" : $"{Env("MODEL")}-{Reasoning}-{Reader}";
        model += corpus.Count < VoiceEval.Corpus().Count ? $"-{corpus.Count}" : "";
        var perCommand = Math.Max(1, results.Count);
        var cost = Rates is var (euroIn, euroOut)
            ? string.Create(CultureInfo.InvariantCulture, $"Cost: €{(tokensIn * euroIn + tokensOut * euroOut) / 1_000_000m / perCommand * 1000:0.00} per 1,000 commands at €{euroIn}/M in, €{euroOut}/M out.")
            : "Cost: not computed (set _EURO_IN and _EURO_OUT for this model's rates).";
        var footer = string.Create(CultureInfo.InvariantCulture,
            $"Model `{model}`, {results.Count} cases. Tokens: {tokensIn:N0} in, {tokensOut:N0} out ({tokensIn / perCommand:N0} in, {tokensOut / perCommand:N0} out per command). {cost}");
        var report = VoiceEval.Report($"Voice eval, {model}, {DateTime.UtcNow:yyyy-MM-dd}", results, footer);
        var dir = Path.Combine(VoiceEval.RepoRoot(), "artifacts", "voice-eval");
        Directory.CreateDirectory(dir);
        // Some vendors prefix the model id ("deepseek/deepseek-v4.1-flash-1214").
        await File.WriteAllTextAsync(Path.Combine(dir, $"{DateTime.UtcNow:yyyy-MM-dd}-{model.Replace('/', '-')}.md"), report, Ct);
    }
}
