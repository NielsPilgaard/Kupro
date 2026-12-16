using System.ComponentModel.DataAnnotations;
using Kupro.Api.Features.Meetings;

namespace Kupro.Api.Features.Voice.Reports;

/// <summary>One change Kupro understood, without the workspace's content: no titles, names or values (D9).</summary>
/// <param name="Operation">The kind of change.</param>
/// <param name="Issue">Key of the issue it was for; null when none was chosen.</param>
/// <param name="Confidence">0–1.</param>
/// <param name="Held">Why it waited for a tap.</param>
public sealed record VoiceReportOperation(
    ProposalOperation Operation,
    [StringLength(24), RegularExpression(@"^[A-Z][A-Z0-9]*-\d+$")] string? Issue,
    [Range(0, 1)] double Confidence,
    [MaxLength(4)] IReadOnlyList<VoiceHold>? Held);

/// <summary>What Kupro understood, as the card showed it, without the workspace's content.</summary>
/// <param name="Kind">Changes, a place, or nothing.</param>
/// <param name="Reason">For <c>none</c>: why.</param>
/// <param name="View">For <c>navigate</c>: the kind of page.</param>
/// <param name="Extractor">What read it: the model, or the offline reader.</param>
/// <param name="Operations">For <c>operations</c>: the changes.</param>
public sealed record VoiceReportReading(
    VoiceKind Kind,
    VoiceReason? Reason,
    VoiceView? View,
    ExtractorKind Extractor,
    [MaxLength(20)] IReadOnlyList<VoiceReportOperation>? Operations);

/// <summary>
/// One failed voice command, sent because the person said yes to this one. Who and where come from the session and the
/// route, never from here.
/// </summary>
/// <param name="Trigger">What went wrong.</param>
/// <param name="ConsentTextVersion">Version of the consent text the person said yes to (docs/voice-report-consent.md).</param>
/// <param name="ConsentTextLanguage">The language it was shown in: <c>en</c> or <c>da</c>.</param>
/// <param name="Language">Spoken language: <c>en</c> or <c>da</c>.</param>
/// <param name="Transcript">What Kupro heard, or what was typed.</param>
/// <param name="Audio">The recording: 16 kHz mono 16-bit WAV of about 25 s at most. Leave out for a typed command.</param>
/// <param name="Reading">What Kupro understood, if it answered.</param>
/// <param name="Note">What the person meant, in their own words.</param>
/// <param name="Route">The type of page, as a route pattern such as <c>/$workspace/issues/$key</c>; never ids.</param>
/// <param name="Button">Push-to-talk button style.</param>
/// <param name="Browser">Browser name and version.</param>
/// <param name="Os">Operating system.</param>
/// <param name="AppVersion">Version of the web app or CLI.</param>
/// <param name="LatencyMs">How long the answer took.</param>
public sealed record CreateVoiceReportRequest(
    VoiceReportTrigger Trigger,
    [Range(1, VoiceReportService.ConsentTextVersion)] int ConsentTextVersion,
    [Required, AllowedValues("en", "da")] string ConsentTextLanguage,
    [Required, AllowedValues("en", "da")] string Language,
    [StringLength(1000)] string? Transcript = null,
    [MaxLength(VoiceReportAudio.MaxBytes)] byte[]? Audio = null,
    VoiceReportReading? Reading = null,
    [StringLength(500)] string? Note = null,
    [StringLength(200), RegularExpression(@"^/[A-Za-z0-9/$_.\-]*$")] string? Route = null,
    [StringLength(16)] string? Button = null,
    [StringLength(60)] string? Browser = null,
    [StringLength(60)] string? Os = null,
    [StringLength(40)] string? AppVersion = null,
    [Range(0, 600_000)] int? LatencyMs = null);

/// <summary>The part of a report that can hold personal words: one object beside the audio, never in the database (D10).</summary>
/// <param name="Transcript">What Kupro heard, or what was typed.</param>
/// <param name="Reading">What Kupro understood.</param>
/// <param name="Note">What the person meant.</param>
/// <param name="Route">The type of page.</param>
/// <param name="Button">Push-to-talk button style.</param>
/// <param name="Browser">Browser name and version.</param>
/// <param name="Os">Operating system.</param>
/// <param name="AppVersion">Version of the web app or CLI.</param>
/// <param name="LatencyMs">How long the answer took.</param>
public sealed record VoiceReportContent(
    string? Transcript,
    VoiceReportReading? Reading,
    string? Note,
    string? Route,
    string? Button,
    string? Browser,
    string? Os,
    string? AppVersion,
    int? LatencyMs);

/// <param name="Id">The report.</param>
/// <param name="Workspace">The workspace it was said in.</param>
/// <param name="Trigger">What went wrong.</param>
/// <param name="Status">new, fixing or closed. A closed report's recording and text are already deleted.</param>
/// <param name="Language">Spoken language.</param>
/// <param name="AudioSeconds">Length of the recording; null when there is none.</param>
/// <param name="SentAt">When you sent it.</param>
/// <param name="DeletesBy">Everything is deleted by then at the latest.</param>
public sealed record MyVoiceReport(
    Guid Id, string Workspace, VoiceReportTrigger Trigger, VoiceReportStatus Status, string Language, double? AudioSeconds,
    DateTimeOffset SentAt, DateTimeOffset DeletesBy);

/// <param name="Items">This page, newest first.</param>
/// <param name="NextCursor">Pass as <c>cursor</c> for the next page; null on the last.</param>
public sealed record MyVoiceReportPage(IReadOnlyList<MyVoiceReport> Items, string? NextCursor);

/// <param name="Report">The report.</param>
/// <param name="Content">What was sent with it; null once closed.</param>
public sealed record MyVoiceReportDetail(MyVoiceReport Report, VoiceReportContent? Content);

/// <summary>A report as an operator sees it. Who sent it, and from which workspace, isn't shown: the work doesn't need it.</summary>
/// <param name="Id">The report.</param>
/// <param name="Trigger">What went wrong.</param>
/// <param name="Status">new, fixing or closed.</param>
/// <param name="Language">Spoken language.</param>
/// <param name="AudioSeconds">Length of the recording; null when there is none.</param>
/// <param name="CorpusCase">Rewritten as a corpus case.</param>
/// <param name="SentAt">When it was sent.</param>
/// <param name="DaysLeft">Whole days until everything is deleted.</param>
public sealed record OperatorVoiceReport(
    Guid Id, VoiceReportTrigger Trigger, VoiceReportStatus Status, string Language, double? AudioSeconds, bool CorpusCase,
    DateTimeOffset SentAt, int DaysLeft);

/// <param name="Items">This page: new first, then fixing, then closed; the one that goes first on top.</param>
/// <param name="Total">Rows matching the filter.</param>
/// <param name="NextCursor">Pass as <c>cursor</c> for the next page; null on the last.</param>
public sealed record OperatorVoiceReportPage(IReadOnlyList<OperatorVoiceReport> Items, int Total, string? NextCursor);

/// <param name="Report">The report.</param>
/// <param name="Content">What was sent with it; null once closed.</param>
/// <param name="OperatorNote">The operators' own note; null once closed.</param>
public sealed record OperatorVoiceReportDetail(OperatorVoiceReport Report, VoiceReportContent? Content, string? OperatorNote);

/// <param name="New">Reports nobody has reviewed.</param>
/// <param name="Fixing">Reviewed and being worked on.</param>
/// <param name="Closed">Closed, with the recording and text deleted.</param>
/// <param name="CorpusCases">Of all these, how many became a corpus case.</param>
/// <param name="OldestNewDaysLeft">Days until the oldest unreviewed report is deleted; null when there is none.</param>
public sealed record OperatorVoiceReportSummary(int New, int Fixing, int Closed, int CorpusCases, int? OldestNewDaysLeft);

/// <param name="Status">New status. <c>closed</c> deletes the recording and the text at once and can't be taken back.</param>
/// <param name="CorpusCase">Whether it was rewritten as a corpus case.</param>
/// <param name="Note">The operators' own note; empty removes it.</param>
public sealed record UpdateVoiceReportRequest(
    VoiceReportStatus? Status = null, bool? CorpusCase = null, [StringLength(500)] string? Note = null);

/// <summary>The one format a report's audio may have: what the browser recorded (web/src/lib/microphone.ts).</summary>
public static class VoiceReportAudio
{
    public const string ContentType = "audio/wav";

    /// <summary>25 s of 16 kHz mono 16-bit samples, with room for the header and the last block.</summary>
    public const int MaxBytes = HeaderBytes + (26 * BytesPerSecond);

    private const int HeaderBytes = 44;
    private const int BytesPerSecond = 32_000;

    /// <summary>A 16 kHz mono 16-bit PCM WAV with samples in it: nothing else is stored or played back.</summary>
    public static bool IsUtterance(ReadOnlySpan<byte> wav) =>
        wav.Length > HeaderBytes && wav.Length <= MaxBytes
        && wav[..4].SequenceEqual("RIFF"u8) && wav[8..16].SequenceEqual("WAVEfmt "u8) && wav[36..40].SequenceEqual("data"u8)
        && BitConverter.ToUInt16(wav[20..22]) == 1 && BitConverter.ToUInt16(wav[22..24]) == 1
        && BitConverter.ToUInt32(wav[24..28]) == 16_000 && BitConverter.ToUInt16(wav[34..36]) == 16;
}
