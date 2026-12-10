using Kupro.Tests.Infrastructure;

namespace Kupro.Tests.Voice;

/// <summary>
/// Task 048, offline mode: the whole corpus through the offline reader (no model is set up), with hard thresholds. The
/// report goes to <c>tests/Kupro.Tests/TestResults/voice-eval-offline.md</c>. Run with <c>KUPRO_VOICE_EVAL_PIN=1</c> to
/// rewrite <c>corpus/offline-passing.txt</c> after the reader got better.
/// </summary>
public sealed class VoiceEvalTests(PostgresFixture postgres) : ApiTestBase(postgres)
{
    private const double ClearTarget = 0.90;

    [Fact]
    public async Task The_offline_reader_meets_the_corpus_thresholds()
    {
        var corpus = VoiceEval.Corpus();
        var (client, slug) = await VoiceEval.SeedAsync(Factory, Ct);

        var results = await VoiceEval.RunAsync(client, slug, corpus, Ct);

        var report = VoiceEval.Report("Voice eval, offline reader", results);
        var output = Path.Combine(VoiceEval.RepoRoot(), "tests", "Kupro.Tests", "TestResults");
        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, "voice-eval-offline.md"), report, Ct);

        var pinnedFile = Path.Combine(VoiceEval.CorpusDirectory(), "offline-passing.txt");
        var passing = results.Where(r => r.Pass).Select(r => r.Case.Id).Order(StringComparer.Ordinal).ToList();
        if (Environment.GetEnvironmentVariable("KUPRO_VOICE_EVAL_PIN") == "1")
        {
            await File.WriteAllLinesAsync(pinnedFile, passing, Ct);
        }

        var clear = results.Where(r => r.Case.Clear).ToList();
        var changedNegatives = results.Where(r => r.Case.Negative && r.Changed).Select(r => $"{r.Case.Id}: {r.Got}").ToList();
        var pinned = File.Exists(pinnedFile) ? (await File.ReadAllLinesAsync(pinnedFile, Ct)).Where(l => l.Trim().Length > 0).ToHashSet() : [];
        var regressed = results.Where(r => pinned.Contains(r.Case.Id) && !r.Pass).Select(r => $"{r.Case.Id}: {r.Got}").ToList();

        corpus.Count.ShouldBeGreaterThanOrEqualTo(500);
        corpus.Count(c => c.Lang == "da").ShouldBeGreaterThanOrEqualTo(250);
        changedNegatives.ShouldBeEmpty("a question, negation or chat must never propose a change (D4)");
        regressed.ShouldBeEmpty("a case that passed before must still pass");
        ((double)clear.Count(r => r.Pass) / clear.Count).ShouldBeGreaterThanOrEqualTo(ClearTarget, report);
    }
}
