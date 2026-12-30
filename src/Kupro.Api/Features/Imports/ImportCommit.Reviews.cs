using Kupro.Api.Data;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Comments;
using Kupro.Api.Features.Decisions;
using Kupro.Import.Snapshot;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Imports;

/// <summary>Reviews from a Kupro export or a snapshot (task 091): comments that point at a description version and a decision.</summary>
public sealed partial class ImportCommit
{
    /// <summary>The description versions the source has, by item, from the descriptions pass. Only items with more than one have any.</summary>
    private readonly Dictionary<string, List<DescribedVersion>> _described = new(StringComparer.Ordinal);

    /// <summary>What the reviews among <paramref name="batch"/> can point at: the version here of each, and decisions by number.</summary>
    private async Task<ReviewTargets> ReviewTargetsAsync(KuproDbContext db, IReadOnlyList<SourceComment> batch, CancellationToken ct)
    {
        // One on a checklist item folded into its parent is about another text.
        var reviews = batch.Where(c => c.ReviewedVersion is >= 1 && _fit.HolderOf(c.Item) == c.Item).ToList();
        if (reviews.Count == 0)
        {
            return new ReviewTargets([], []);
        }

        var ids = reviews.Select(c => IssueOf(c.Item)!.Value).Distinct().ToList();
        var items = reviews.Select(c => c.Item).Distinct().ToList();
        var issues = await db.Issues.AsNoTracking().Where(i => ids.Contains(i.Id))
            .Select(i => new { i.Id, i.Description, Version = new HeldVersion(i.Id, i.DescriptionVersion, i.DescriptionVia, i.DescriptionAt) }).ToDictionaryAsync(i => i.Id, ct);
        var held = (await db.IssueVersions.AsNoTracking().Where(v => ids.Contains(v.IssueId))
            .Select(v => new HeldVersion(v.IssueId, v.Number, v.Via, v.WrittenAt)).ToListAsync(ct))
            .Concat(issues.Values.Select(i => i.Version)).ToDictionary(v => (v.IssueId, v.Number));

        // The source's current text as last read. In an open conflict that is an older one, so it says nothing.
        var disputed = await db.ImportConflicts
            .Where(c => c.ImportId == _importId && ids.Contains(c.IssueId) && c.Field == ImportedField.Description && c.State == ImportConflictState.Open)
            .Select(c => c.IssueId).ToListAsync(ct);
        var latest = (await db.ImportedItems.AsNoTracking()
            .Where(i => i.ImportId == _importId && i.SourceKind == ImportedKinds.Item && items.Contains(i.SourceId) && i.LastValues != null && !disputed.Contains(i.EntityId))
            .Select(i => new { i.EntityId, i.LastValues }).ToListAsync(ct))
            .ToDictionary(i => i.EntityId, i => ImportedField.Deserialize(i.LastValues!).Description);
        var current = latest.Where(l => issues.TryGetValue(l.Key, out var issue) && issue.Description == l.Value).ToDictionary(l => l.Key, l => issues[l.Key].Version.Number);

        // Edited here since: the source's text is an older version, if it was kept.
        var edited = latest.Keys.Except(current.Keys).ToList();
        if (edited.Count > 0)
        {
            foreach (var version in await db.IssueVersions.AsNoTracking().Where(v => edited.Contains(v.IssueId)).OrderBy(v => v.Number)
                .Select(v => new { v.IssueId, v.Number, v.Body }).ToListAsync(ct))
            {
                if (version.Body == latest[version.IssueId])
                {
                    current[version.IssueId] = version.Number;
                }
            }
        }

        var versions = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var review in reviews)
        {
            if (VersionHere(review, IssueOf(review.Item)!.Value, held, current) is { } version)
            {
                versions[review.Id] = version;
            }
        }

        return new ReviewTargets(
            versions,
            await db.Decisions.Where(d => ids.Contains(d.IssueId) && d.Via == Surface.Import).ToDictionaryAsync(d => (d.IssueId, d.Number), d => d.Id, ct));
    }

    /// <summary>
    /// The version here that holds the text a review is about; null when none is known to. Numbers match only for the
    /// versions the issue was first imported with: a re-run writes the source's new text as the next one here.
    /// </summary>
    private int? VersionHere(SourceComment review, Guid issue, Dictionary<(Guid IssueId, int Number), HeldVersion> held, Dictionary<Guid, int> current)
    {
        var asked = review.ReviewedVersion!.Value;
        if (!_described.TryGetValue(review.Item, out var described))
        {
            return asked == 1 && current.TryGetValue(issue, out var only) ? only : null;
        }

        // The text of one that wasn't kept is the next one's, as everywhere.
        if (described.Count(v => v.Current) != 1 || described.Where(v => v.Number >= asked).MinBy(v => v.Number) is not { } source)
        {
            return null;
        }

        if (held.TryGetValue((issue, source.Number), out var same) && same.Via == Surface.Import && SameTime(same.At, source.Created))
        {
            return asked;
        }

        return source.Current && current.TryGetValue(issue, out var number) ? number : null;
    }

    /// <summary>Equal as far as the database keeps it: to the microsecond.</summary>
    private static bool SameTime(DateTimeOffset? a, DateTimeOffset? b) =>
        a is { } x && b is { } y ? (x - y).Duration() < TimeSpan.FromMilliseconds(1) : a is null && b is null;

    /// <summary>
    /// Whether a comment comes in as the review it was. One about a text that isn't here becomes a plain comment, with its quote.
    /// </summary>
    private static bool IsReview(SourceComment comment, ReviewTargets targets) => targets.Versions.ContainsKey(comment.Id);

    private static void SetReview(Comment comment, SourceComment source, ReviewTargets targets, ImportReferences references, Func<string?, Guid> member)
    {
        comment.ReviewedVersion = targets.Versions[source.Id];
        if (source.Finding is not { } finding)
        {
            return;
        }

        // Rewritten as the description is, or the quote would no longer be in it.
        string? Text(string? text, int max) => references.Rewrite(text, source.Item) is { Length: > 0 } said ? ImportDescription.Cut(said, max) : null;

        comment.Blocking = finding.Blocking;
        comment.Quote = Text(finding.Quote, ReviewRules.MaxQuote);
        comment.DecisionId = finding.Decision is { } number && targets.Decisions.TryGetValue((comment.IssueId, number), out var decision) ? decision : null;
        // The reader lets a null in a list through; the rules refuse it, and a finding is worth keeping without its link.
        comment.Code = finding.Code.Select(c => CodeReferences.Normalize(c is null ? null : new CodeReference(c.Repo, c.Commit, c.Path, c.Lines)).Value)
            .OfType<CodeReference>().Take(DecisionRules.MaxCode).ToList() is { Count: > 0 } code ? code : null;
        if (finding.Resolved is { } at)
        {
            (comment.ResolvedById, comment.ResolvedVia, comment.ResolvedAt) = (member(finding.ResolvedBy), Surface.Import, at.ToUniversalTime());
            comment.ResolvedReply = Text(finding.Reply, ReviewRules.MaxReply);
        }
    }

    /// <param name="Versions">The version here each review is about, by the comment's source ID.</param>
    /// <param name="Decisions">The issues' decisions.</param>
    private sealed record ReviewTargets(Dictionary<string, int> Versions, Dictionary<(Guid IssueId, int Number), Guid> Decisions);

    private sealed record DescribedVersion(int Number, bool Current, DateTimeOffset? Created);

    private sealed record HeldVersion(Guid IssueId, int Number, Surface? Via, DateTimeOffset? At);
}
