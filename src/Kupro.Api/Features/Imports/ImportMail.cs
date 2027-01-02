using System.Globalization;
using Kupro.Api.Features.Email;
using Kupro.Import.Snapshot;

namespace Kupro.Api.Features.Imports;

/// <summary>
/// The import's emails to its owner, EN and DA (ADR-019 Email, docs/branding.md glossary). Each has one button with the
/// next step; <see cref="EmailHtml"/> makes it from a link on its own line, and small links from the ones after text.
/// </summary>
/// <param name="WorkspaceUrl">From <see cref="EmailLink.Workspace"/>. Null without a public address: the emails then say where to look.</param>
public sealed record ImportMail(string To, string Locale, string Workspace, string SourceKind, string? WorkspaceUrl, Guid ImportId)
{
    private bool Danish => Locale.StartsWith("da", StringComparison.OrdinalIgnoreCase);

    private string Source => Danish && SourceKind == SourceKinds.Snapshot ? "et snapshot" : ImportDescription.SourceName(SourceKind);

    private string ImportUrl => $"{WorkspaceUrl}/imports/{ImportId}";

    /// <param name="counts">What the import brought in.</param>
    /// <param name="toInvite">Whether it left people as placeholders who can still be invited.</param>
    public EmailMessage Done(ImportRunCounts counts, bool toInvite)
    {
        var issues = Count(counts.Issues, "opgave", "opgaver", "issue", "issues");
        string?[] others =
        [
            Item(counts.Projects, "projekt", "projekter", "project", "projects"),
            Item(counts.Sprints, "sprint", "sprints", "sprint", "sprints"),
            Item(counts.Comments, "kommentar", "kommentarer", "comment", "comments"),
            Item(counts.Attachments, "vedhæftet fil", "vedhæftede filer", "attachment", "attachments"),
        ];
        var list = string.Join("\n", others.OfType<string>());
        var missing = Count(counts.AttachmentsMissing, "fil", "filer", "file", "files");
        return new EmailMessage(To,
            Danish ? $"Importen fra {Source} til {Workspace} er færdig" : $"Your import from {Source} into {Workspace} is done",
            Paragraphs(
                Danish ? $"{issues} ligger nu i {Workspace}." : $"{issues} {(counts.Issues == 1 ? "is" : "are")} now in {Workspace}.",
                list.Length == 0 ? null : (Danish ? "Med fulgte også:\n" : "Along with them came:\n") + list,
                counts.AttachmentsMissing == 0 ? null
                    : Danish ? $"{missing} kunne ikke hentes. Linket til kilden står stadig i teksten."
                    : $"{missing} could not be fetched. The link to the source is still in the text.",
                Button("Åbn arbejdsområdet", "Open the workspace", WorkspaceUrl),
                WorkspaceUrl is null || !toInvite ? null
                    : Danish ? $"Nogle personer fra kilden er pladsholdere, til du inviterer dem. Invitér dem: {ImportUrl}?tab=people"
                    : $"Some people from the source are placeholders until you invite them. Invite them: {ImportUrl}?tab=people",
                WorkspaceUrl is null ? null
                    : Danish ? $"Rapporten viser, hvad der kom med, og hvad der blev sprunget over. Se rapporten: {ImportUrl}"
                    : $"The report shows what came across and what was skipped. See the report: {ImportUrl}"));
    }

    public EmailMessage Stopped(string? error) => new(To,
        Danish ? $"Importen fra {Source} til {Workspace} stoppede" : $"Your import from {Source} into {Workspace} stopped",
        Paragraphs(
            error,
            Danish ? "Kupro beholder det, der nåede at komme med. Kør importen igen for at fortsætte." : "Kupro keeps what it finished. Run the import again to continue.",
            Button("Åbn importen", "Open the import", ImportUrl)));

    public EmailMessage SyncOff() => new(To,
        Danish ? $"Automatisk synkronisering fra {Source} til {Workspace} er slået fra" : $"Auto-sync from {Source} into {Workspace} is off",
        Paragraphs(
            Danish ? "Hverken kilden eller de importerede opgaver har ændret sig i 30 dage. Slå synkroniseringen til igen, eller afslut importen."
                : "Neither the source nor the imported issues changed for 30 days. Turn auto-sync back on, or finish the import.",
            Button("Åbn importen", "Open the import", ImportUrl)));

    private string Button(string danish, string english, string? url) => WorkspaceUrl is null
        ? Danish ? "Du finder importen under Indstillinger → Import i Kupro." : "The import is under Settings → Import in Kupro."
        : $"{(Danish ? danish : english)}:\n{url}";

    private string? Item(int count, string daOne, string daMany, string enOne, string enMany) =>
        count == 0 ? null : $"- {Count(count, daOne, daMany, enOne, enMany)}";

    private string Count(int count, string daOne, string daMany, string enOne, string enMany) =>
        $"{count.ToString("N0", CultureInfo.GetCultureInfo(Danish ? "da-DK" : "en-GB"))} {(Danish, count) switch { (true, 1) => daOne, (true, _) => daMany, (false, 1) => enOne, _ => enMany }}";

    private static string Paragraphs(params string?[] paragraphs) => string.Join("\n\n", paragraphs.Where(p => !string.IsNullOrWhiteSpace(p)));
}
