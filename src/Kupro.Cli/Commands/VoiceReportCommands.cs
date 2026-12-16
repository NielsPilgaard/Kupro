using System.CommandLine;
using System.Globalization;
using System.Runtime.InteropServices;
using Kupro.Cli.Api.Models;

namespace Kupro.Cli.Commands;

/// <summary>
/// Voice reports (task 059): <c>say --report</c> sends a command Kupro didn't understand, <c>me voice-reports</c> is what
/// you sent, and <c>operator voice-reports</c> is Kupro's staff reviewing them. Words only: recordings are web-only.
/// </summary>
internal static class VoiceReportCommands
{
    /// <summary>Version of <see cref="ConsentText"/>: the typed text in docs/voice-report-consent.md.</summary>
    private const int ConsentTextVersion = 1;

    private const string ConsentText = """
        Send this command to Kupro?
        We use it to make voice commands better, never to train AI models.
        What we get: what you typed, what Kupro understood, your language, operating system and CLI version, and your note if you write one.
        Who reads it: only Kupro's own team.
        How long: we delete it within 30 days. You can delete it sooner with `kupro me voice-reports delete`.
        We may publish the sentence as a test, with names and titles replaced.
        """;

    /// <summary>
    /// Asks about this one command and sends it on a yes. Only a person at a terminal can answer: never <c>--yes</c>, JSON
    /// output or a pipe, so consent can't be scripted away.
    /// </summary>
    public static async Task OfferAsync(CommandContext c, string said, string? language, VoiceInterpretation reading, CancellationToken ct)
    {
        var input = Cli.Runtime.Value is { } runtime ? runtime.In : Console.IsInputRedirected ? null : Console.In;
        if (input is null || c.Out.Json)
        {
            throw new CliException("--report asks for your consent, so it needs a terminal. --yes doesn't answer it.");
        }

        var api = await c.InWorkspaceAsync(ct);
        if ((await api.GetAsync(cancellationToken: ct))!.VoiceReports != VoiceReportSetting.Allowed)
        {
            await c.Out.MessageAsync("Voice reports are off here, so nothing was sent.");
            return;
        }

        await c.Out.MessageAsync($"\n{ConsentText}");
        await c.Out.Writer.WriteAsync("Send it? [y/N] ".AsMemory(), ct);
        if ((await input.ReadLineAsync(ct))?.Trim().ToLowerInvariant() is not ("y" or "yes" or "j" or "ja"))
        {
            await c.Out.MessageAsync("Nothing was sent.");
            return;
        }

        await c.Out.Writer.WriteAsync("What did you mean? (optional) ".AsMemory(), ct);
        var note = (await input.ReadLineAsync(ct))?.Trim();
        var report = await api.Voice.Reports.PostAsync(new CreateVoiceReportRequest
        {
            Trigger = VoiceReportTrigger.NotUnderstood,
            ConsentTextVersion = ConsentTextVersion,
            ConsentTextLanguage = "en",
            Language = language ?? (await c.Api.Api.V1.Me.GetAsync(cancellationToken: ct))!.Locale,
            Transcript = said,
            Reading = new VoiceReportReading { Kind = reading.Kind, Reason = reading.Reason, Extractor = reading.Extractor },
            Note = string.IsNullOrEmpty(note) ? null : note,
            Os = RuntimeInformation.OSDescription is { Length: > 60 } os ? os[..60] : RuntimeInformation.OSDescription,
            AppVersion = CliVersion.Current.Split('+')[0],
        }, cancellationToken: ct);
        await c.Out.MessageAsync($"Sent. Thank you. See or delete it with `kupro me voice-reports`; it is gone by {Date(report!.DeletesBy)}.");
    }

    public static Command Mine()
    {
        var reports = new Command("voice-reports", "Voice commands you sent to Kupro's team. Deleted within 30 days, or sooner by you.");

        var limit = new Option<int?>("--limit") { Description = "Page size 1-200 (default 50)." };
        var cursor = new Option<string?>("--cursor") { Description = "Next page, from the previous output." };
        reports.Subcommands.Add(new ApiCommand("list", "List what you sent, newest first.", "listMyVoiceReports") { limit, cursor }
            .Handle(async (c, ct) =>
            {
                var page = (await c.Api.Api.V1.Me.VoiceReports.GetAsync(r =>
                {
                    r.QueryParameters.Limit = c.Get(limit);
                    r.QueryParameters.Cursor = c.Get(cursor);
                }, ct))!;
                if (c.Out.Json)
                {
                    await c.Out.ItemAsync(page);
                    return;
                }

                await c.Out.ListAsync(page.Items ?? [], ["ID", "SENT", "WORKSPACE", "WHY", "RECORDING", "STATUS", "GONE BY"],
                    r => [r.Id?.ToString(), Date(r.SentAt), r.Workspace, Cli.Dashed(r.Trigger.ToString()!), Seconds(r.AudioSeconds),
                        Cli.Dashed(r.Status.ToString()!), Date(r.DeletesBy)]);
                await MoreAsync(c, page.NextCursor);
            }));

        var id = new Argument<Guid>("id") { Description = "Report id, from `me voice-reports list`." };
        reports.Subcommands.Add(new ApiCommand("show", "Show everything that was sent in one report.", "getMyVoiceReport") { id }
            .Handle(async (c, ct) =>
            {
                var d = (await c.Api.Api.V1.Me.VoiceReports[c.Get(id)].GetAsync(cancellationToken: ct))!;
                var r = d.Report!;
                await c.Out.ItemAsync(d, [("Sent", Date(r.SentAt)), ("Workspace", r.Workspace), ("Why", Cli.Dashed(r.Trigger.ToString()!)),
                    ("Status", Cli.Dashed(r.Status.ToString()!)), ("Gone by", Date(r.DeletesBy)), .. Content(d.Content, r.AudioSeconds)]);
            }));

        var output = AudioOutput();
        reports.Subcommands.Add(new ApiCommand("audio", "Save the recording in a report you sent.", "getMyVoiceReportAudio") { id, output }
            .Handle(async (c, ct) => await SaveAsync(c, await c.Api.Api.V1.Me.VoiceReports[c.Get(id)].Audio.GetAsync(cancellationToken: ct), c.Get(output)!, ct)));

        reports.Subcommands.Add(new ApiCommand("delete", "Delete a report you sent, now. This withdraws your consent.", "deleteMyVoiceReport") { id }
            .Handle(async (c, ct) =>
            {
                await c.Api.Api.V1.Me.VoiceReports[c.Get(id)].DeleteAsync(cancellationToken: ct);
                await c.Out.MessageAsync("Deleted: the recording and the text are gone.");
            }));
        return reports;
    }

    public static Command Operator()
    {
        var reports = new Command("voice-reports",
            "Failed voice commands people sent us. Opening and listening is logged; everything is deleted within 30 days.");

        var trigger = Cli.EnumOption<VoiceReportTrigger>("--trigger", "What went wrong");
        var status = Cli.EnumOption<VoiceReportStatus>("--status", "Only these");
        var language = new Option<string?>("--language", "-l") { Description = "Spoken language: en or da." };
        language.AcceptOnlyFromAmong("en", "da");
        var limit = new Option<int?>("--limit") { Description = "Page size 1-200 (default 50)." };
        var cursor = new Option<string?>("--cursor") { Description = "Next page, from the previous output." };
        reports.Subcommands.Add(new ApiCommand("list", "Reports to review, the one that is deleted first on top.", "listOperatorVoiceReports")
            { trigger, status, language, limit, cursor }.Handle(async (c, ct) =>
            {
                var page = (await c.Api.Api.V1.Operator.VoiceReports.GetAsync(r =>
                {
                    r.QueryParameters.Trigger = c.Get(trigger);
                    r.QueryParameters.Status = c.Get(status);
                    r.QueryParameters.Language = c.Get(language);
                    r.QueryParameters.Limit = c.Get(limit);
                    r.QueryParameters.Cursor = c.Get(cursor);
                }, ct))!;
                if (c.Out.Json)
                {
                    await c.Out.ItemAsync(page);
                    return;
                }

                await c.Out.ListAsync(page.Items ?? [], ["ID", "SENT", "DAYS LEFT", "STATUS", "WHY", "LANGUAGE", "RECORDING", "CORPUS"],
                    r => [r.Id?.ToString(), Date(r.SentAt), r.DaysLeft?.ToString(CultureInfo.InvariantCulture), Cli.Dashed(r.Status.ToString()!),
                        Cli.Dashed(r.Trigger.ToString()!), r.Language, Seconds(r.AudioSeconds), r.CorpusCase == true ? "yes" : ""]);
                await MoreAsync(c, page.NextCursor);
            }));

        reports.Subcommands.Add(new ApiCommand("summary", "How many wait for review, and the days the oldest has left.", "getOperatorVoiceReportSummary")
            .Handle(async (c, ct) =>
            {
                var s = (await c.Api.Api.V1.Operator.VoiceReports.Summary.GetAsync(cancellationToken: ct))!;
                static string N(int? n) => (n ?? 0).ToString(CultureInfo.InvariantCulture);
                await c.Out.ItemAsync(s, ("New", N(s.New)), ("Fixing", N(s.Fixing)), ("Closed", N(s.Closed)), ("Corpus cases", N(s.CorpusCases)),
                    ("Oldest new: days left", s.OldestNewDaysLeft?.ToString(CultureInfo.InvariantCulture)));
            }));

        var id = new Argument<Guid>("id") { Description = "Report id, from `operator voice-reports list`." };
        reports.Subcommands.Add(new ApiCommand("show", "Open one report: what was heard, understood and noted. Logged.", "getOperatorVoiceReport") { id }
            .Handle(async (c, ct) =>
            {
                var d = (await c.Api.Api.V1.Operator.VoiceReports[c.Get(id)].GetAsync(cancellationToken: ct))!;
                var r = d.Report!;
                await c.Out.ItemAsync(d, [("Why", Cli.Dashed(r.Trigger.ToString()!)), ("Status", Cli.Dashed(r.Status.ToString()!)),
                    ("Days left", r.DaysLeft?.ToString(CultureInfo.InvariantCulture)), ("Language", r.Language),
                    .. Content(d.Content, r.AudioSeconds), ("Corpus case", r.CorpusCase == true ? "yes" : "no"), ("Our note", d.OperatorNote)]);
            }));

        var output = AudioOutput();
        reports.Subcommands.Add(new ApiCommand("audio", "Save a report's recording to listen to it. Logged. Delete the file when you're done.",
            "getOperatorVoiceReportAudio") { id, output }
            .Handle(async (c, ct) => await SaveAsync(c, await c.Api.Api.V1.Operator.VoiceReports[c.Get(id)].Audio.GetAsync(cancellationToken: ct), c.Get(output)!, ct)));

        var newStatus = Cli.EnumOption<VoiceReportStatus>("--status", "New status; closed deletes the recording and the text at once");
        var corpus = new Option<bool?>("--corpus-case") { Description = "Whether it was rewritten as a corpus case (true or false)." };
        var note = new Option<string?>("--note") { Description = "Our own note; empty removes it." };
        reports.Subcommands.Add(new ApiCommand("update", "Change a report's status, corpus mark or note. Logged.", "updateOperatorVoiceReport")
            { id, newStatus, corpus, note }.Handle(async (c, ct) =>
            {
                var r = await c.Api.Api.V1.Operator.VoiceReports[c.Get(id)].PatchAsync(
                    new UpdateVoiceReportRequest { Status = c.Get(newStatus), CorpusCase = c.Get(corpus), Note = c.Get(note) }, cancellationToken: ct);
                await c.Out.DoneAsync(r!, r!.Status == VoiceReportStatus.Closed ? "Closed: the recording and the text are deleted." : "Report updated.");
            }));

        reports.Subcommands.Add(new ApiCommand("delete", "Delete a report that can't be used, such as one where someone else is heard. Logged.",
            "deleteOperatorVoiceReport") { id }.Handle(async (c, ct) =>
            {
                await c.Api.Api.V1.Operator.VoiceReports[c.Get(id)].DeleteAsync(cancellationToken: ct);
                await c.Out.MessageAsync("Deleted: the recording and the text are gone.");
            }));
        return reports;
    }

    private static (string Label, string? Value)[] Content(VoiceReportContent? content, double? audio) => content is null
        ? [("Content", "deleted")]
        :
        [
            ("Recording", Seconds(audio)), ("Heard", content.Transcript), ("Understood", Understood(content.Reading)),
            ("Note", content.Note), ("Page", content.Route), ("Button", content.Button), ("Browser", content.Browser),
            ("System", content.Os), ("Version", content.AppVersion),
            ("Took", content.LatencyMs is { } ms ? $"{ms.ToString(CultureInfo.InvariantCulture)} ms" : null),
        ];

    private static string? Understood(VoiceReportReading? reading) => reading?.Kind switch
    {
        null => null,
        VoiceKind.Operations => string.Join(", ", (reading.Operations ?? []).Select(o =>
            $"{Cli.Dashed(o.Operation.ToString()!)} {o.Issue} ({(o.Confidence ?? 0).ToString("0%", CultureInfo.InvariantCulture)})".Replace("  ", " "))),
        VoiceKind.Navigate => $"open {(reading.View is { } view ? Cli.Dashed(view.ToString()) : "a page")}",
        _ => $"nothing: {(reading.Reason is { } reason ? Cli.Dashed(reason.ToString()) : "no reason")}",
    };

    private static Option<FileInfo> AudioOutput() => new("--output", "-o") { Description = "Save the WAV to this file.", Required = true };

    private static async Task SaveAsync(CommandContext c, Stream? audio, FileInfo target, CancellationToken ct)
    {
        await using var source = audio ?? throw new CliException("This report has no recording, or it is deleted.");
        await using var sink = target.Create();
        await source.CopyToAsync(sink, ct);
        await c.Out.MessageAsync($"Saved the recording to {target.FullName}.");
    }

    private static Task MoreAsync(CommandContext c, string? next) =>
        next is null ? Task.CompletedTask : c.Out.MessageAsync($"More: --cursor {next}");

    private static string? Date(DateTimeOffset? at) => at?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Seconds(double? seconds) => seconds is { } s ? $"{s.ToString("0.#", CultureInfo.InvariantCulture)} s" : "none";
}
