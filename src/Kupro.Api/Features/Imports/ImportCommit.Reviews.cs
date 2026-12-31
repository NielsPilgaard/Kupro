using Kupro.Api.Data;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Comments;
using Kupro.Api.Features.Decisions;
using Kupro.Import.Snapshot;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Imports;

/// <summary>Reviews from a Kupro export or a snapshot (task 091), which has a review and its findings as comments.</summary>
public sealed partial class ImportCommit
{
    /// <summary>The description versions the source has, by item, from the descriptions pass. Only items with more than one have any.</summary>
    private readonly Dictionary<string, List<DescribedVersion>> _described = new(StringComparer.Ordinal);

    /// <summary>
    /// The reviews and the findings among <paramref name="batch"/>. One about a text that isn't here is in neither and
    /// becomes a plain comment, with its quote; so does a finding whose review did, or that comes before its review.
    /// </summary>
    private async Task<ReviewTargets> ReviewTargetsAsync(KuproDbContext db, IReadOnlyList<SourceComment> batch, ImportReferences references, CancellationToken ct)
    {
        // One on a checklist item folded into its parent is about another text.
        var about = batch.Where(c => _fit.HolderOf(c.Item) == c.Item).ToList();
        var versions = await VersionsHereAsync(db, about.Where(c => c is { ReviewedVersion: >= 1, Finding: null }).ToList(), ct);
        var reviews = about.Where(c => versions.ContainsKey(c.Id)).ToDictionary(c => c.Id, c => new ReviewHere(Guid.CreateVersion7(), IssueOf(c.Item)!.Value, versions[c.Id]), StringComparer.Ordinal);

        var findings = about.Where(c => c.Finding is not null && c.Review is not null).ToList();
        var known = new Dictionary<string, ReviewHere>(reviews, StringComparer.Ordinal);
        var earlier = findings.Select(c => c.Review!).Where(id => !known.ContainsKey(id)).Distinct().ToList();
        if (earlier.Count > 0)
        {
            foreach (var row in await db.ImportedItems.AsNoTracking()
                .Where(i => i.ImportId == _importId && i.SourceKind == ImportedKinds.Comment && i.EntityKind == ImportedEntityKind.Review && earlier.Contains(i.SourceId))
                .Join(db.Reviews, i => i.EntityId, r => r.Id, (i, r) => new { i.SourceId, r.Id, r.IssueId, r.Version }).ToListAsync(ct))
            {
                known[row.SourceId] = new ReviewHere(row.Id, row.IssueId, row.Version);
            }
        }

        var ours = findings.Where(c => known.TryGetValue(c.Review!, out var review) && review.IssueId == IssueOf(c.Item)).ToDictionary(c => c.Id, c => known[c.Review!], StringComparer.Ordinal);
        var issues = ours.Values.Select(r => r.IssueId).Distinct().ToList();
        return new ReviewTargets(
            reviews,
            ours,
            await QuotesAsWrittenAsync(db, [.. findings.Where(c => ours.ContainsKey(c.Id))], ours, references, ct),
            issues.Count == 0 ? [] : await db.Decisions.Where(d => issues.Contains(d.IssueId) && d.Via == Surface.Import).ToDictionaryAsync(d => (d.IssueId, d.Number), d => d.Id, ct));
    }

    /// <summary>The version here each of <paramref name="reviews"/> is about, for those whose text is here.</summary>
    private async Task<Dictionary<string, int>> VersionsHereAsync(KuproDbContext db, List<SourceComment> reviews, CancellationToken ct)
    {
        if (reviews.Count == 0)
        {
            return [];
        }

        var ids = reviews.Select(c => IssueOf(c.Item)!.Value).Distinct().ToArray();

        // As a review handed in here does: a description's writer takes the same lock before dropping a text.
        await db.Database.ExecuteSqlAsync(
            $"SELECT id FROM issues WHERE id = ANY({ids}) AND workspace_id = {db.CurrentWorkspaceId} ORDER BY id FOR NO KEY UPDATE", ct);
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

        return versions;
    }

    /// <summary>
    /// The findings whose quote stays as written. A quote is rewritten as the description is, but it doesn't show that it
    /// came from a code block, which the description's rewrite leaves alone.
    /// </summary>
    private async Task<HashSet<string>> QuotesAsWrittenAsync(
        KuproDbContext db, List<SourceComment> findings, Dictionary<string, ReviewHere> reviews, ImportReferences references, CancellationToken ct)
    {
        var changed = findings.Where(c => c.Finding!.Quote is { } quote && references.Rewrite(quote, c.Item) != quote).ToList();
        if (changed.Count == 0)
        {
            return [];
        }

        var ids = changed.Select(c => IssueOf(c.Item)!.Value).Distinct().ToList();
        var texts = (await db.IssueVersions.AsNoTracking().Where(v => ids.Contains(v.IssueId)).Select(v => new { v.IssueId, v.Number, v.Body }).ToListAsync(ct))
            .Concat(await db.Issues.AsNoTracking().Where(i => ids.Contains(i.Id)).Select(i => new { IssueId = i.Id, Number = i.DescriptionVersion, Body = i.Description }).ToListAsync(ct))
            .ToLookup(v => v.IssueId);
        return changed.Where(c =>
        {
            var text = texts[IssueOf(c.Item)!.Value].Where(v => v.Number >= reviews[c.Id].Version).MinBy(v => v.Number)?.Body;
            return ReviewRules.IsIn(c.Finding!.Quote!, text, null) && !ReviewRules.IsIn(references.Rewrite(c.Finding.Quote, c.Item)!, text, null);
        }).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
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

    private static void SetFinding(Comment comment, SourceComment source, ReviewHere review, ReviewTargets targets, ImportReferences references, Func<string?, Guid> member)
    {
        var finding = source.Finding!;

        // Rewritten as the description is, or the quote would no longer be in it.
        string? Text(string? text, int max) => references.Rewrite(text, source.Item) is { Length: > 0 } said ? ImportDescription.Cut(said, max) : null;

        comment.ReviewId = review.Id;
        comment.Blocking = finding.Blocking;
        comment.Quote = targets.QuotesAsWritten.Contains(source.Id) ? ImportDescription.Cut(finding.Quote!, ReviewRules.MaxQuote) : Text(finding.Quote, ReviewRules.MaxQuote);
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

    /// <param name="Reviews">The reviews to write, by the comment's source ID.</param>
    /// <param name="Findings">The review here of each finding, by the comment's source ID.</param>
    /// <param name="QuotesAsWritten">The findings whose quote isn't rewritten.</param>
    /// <param name="Decisions">The issues' decisions.</param>
    private sealed record ReviewTargets(
        Dictionary<string, ReviewHere> Reviews, Dictionary<string, ReviewHere> Findings, HashSet<string> QuotesAsWritten, Dictionary<(Guid IssueId, int Number), Guid> Decisions);

    private sealed record ReviewHere(Guid Id, Guid IssueId, int Version);

    private sealed record DescribedVersion(int Number, bool Current, DateTimeOffset? Created);

    private sealed record HeldVersion(Guid IssueId, int Number, Surface? Via, DateTimeOffset? At);
}
