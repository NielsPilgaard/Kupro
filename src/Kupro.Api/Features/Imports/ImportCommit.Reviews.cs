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
    /// <summary>What the reviews among <paramref name="batch"/> can point at: each issue's version, and its decisions by number.</summary>
    private async Task<ReviewTargets> ReviewTargetsAsync(KuproDbContext db, IReadOnlyList<SourceComment> batch, CancellationToken ct)
    {
        var ids = batch.Where(c => c.ReviewedVersion is not null).Select(c => IssueOf(c.Item)!.Value).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new ReviewTargets([], []);
        }

        return new ReviewTargets(
            await db.Issues.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.DescriptionVersion, ct),
            await db.Decisions.Where(d => ids.Contains(d.IssueId)).ToDictionaryAsync(d => (d.IssueId, d.Number), d => d.Id, ct));
    }

    /// <summary>
    /// Whether a comment comes in as the review it was. One on a checklist item folded into its parent, or of a version the
    /// issue here never had, would be about another text: it becomes a plain comment, with its quote.
    /// </summary>
    private bool IsReview(SourceComment comment, ReviewTargets targets) =>
        comment.ReviewedVersion is >= 1 and var version && _fit.HolderOf(comment.Item) == comment.Item
        && version <= targets.Versions.GetValueOrDefault(IssueOf(comment.Item)!.Value);

    private static void SetReview(Comment comment, SourceComment source, ReviewTargets targets, ImportReferences references, Func<string?, Guid> member)
    {
        comment.ReviewedVersion = source.ReviewedVersion;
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

    private sealed record ReviewTargets(Dictionary<Guid, int> Versions, Dictionary<(Guid IssueId, int Number), Guid> Decisions);
}
