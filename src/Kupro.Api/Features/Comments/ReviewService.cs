using Kupro.Api.Data;
using Kupro.Api.Features.Decisions;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Realtime;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kupro.Api.Features.Comments;

/// <summary>
/// Reviews of an issue's description (task 091 part 3, ADR-008): one document to read, one call to hand back what was
/// found. Each finding is a comment that points at its <see cref="Review"/>. Kupro never reviews anything itself: the
/// person's own agent does.
/// </summary>
public sealed class ReviewService(
    IDbContextFactory<KuproDbContext> dbFactory, IssueService issues, DecisionService decisions, WorkspaceContext workspace, RealtimeEvents realtime, TimeProvider clock)
{
    /// <summary>Most unresolved findings in one document.</summary>
    private const int MaxShown = 100;

    /// <summary>Most characters of finding text in one document, so an agent can take it in. The newest is always there.</summary>
    private const int MaxShownText = 60_000;

    // ---------------------------------------------------------------- reads

    /// <summary>Everything a reviewer needs; with <paramref name="since"/> also what changed from that version on.</summary>
    public async Task<IssueResult<ReviewDocumentResponse>> ReadAsync(string key, int? since, CancellationToken ct)
    {
        if (await issues.GetAsync(key, ct) is not { } issue)
        {
            return await issues.MissingAsync(key, ct);
        }

        IssueDiffResponse? changed = null;
        if (since is { } from)
        {
            // To the version shown above it, also when someone saves a newer one meanwhile.
            var diff = await issues.DiffAsync(issue.Key, from, issue.Version, ct);
            if (diff.Error is { } error)
            {
                return error;
            }

            changed = diff.Value;
        }

        var decided = await decisions.ListAsync(issue.Key, ct);
        if (decided.Error is { } gone)
        {
            return gone;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var unresolved = db.Comments.Where(c => c.IssueId == issue.Id && c.ReviewId != null && c.ResolvedAt == null);
        var ids = await unresolved.OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id).Take(MaxShown).Select(c => c.Id).ToListAsync(ct);
        ids.Reverse();
        var more = ids.Count < MaxShown ? 0 : await unresolved.CountAsync(ct) - ids.Count;

        List<string> named = [issue.Key, .. new[] { issue.Parent }.OfType<IssueRef>().Concat(issue.Children).Concat(issue.Relations.Select(r => r.Issue)).Select(i => i.Key)];
        var fromOutside = await db.Issues.Where(i => named.Contains(i.Key) && db.FeedbackReports.Any(r => r.IssueId == i.Id)).Select(i => i.Key).ToListAsync(ct);

        // One deleted while this reads has no finding any more.
        var findings = (await CommentService.LoadAsync(db, ids, ct)).Where(c => c.Finding is not null).ToList();
        var room = MaxShownText;
        var tooMany = findings.Count - findings.AsEnumerable().Reverse().TakeWhile((c, n) => (room -= c.Body.Length + (c.Finding!.Quote?.Length ?? 0)) >= 0 || n == 0).Count();
        findings.RemoveRange(0, tooMany);
        more += tooMany;
        var document = new ReviewDocument(issue, decided.Value!, findings, more, changed, since, fromOutside.ToHashSet());
        return new ReviewDocumentResponse(issue.Key, issue.Version, document.ToMarkdown());
    }

    /// <summary>What an issue's detail says about its reviews, for the issues that have any, by issue id.</summary>
    internal static async Task<Dictionary<Guid, ReviewBrief>> BriefsAsync(KuproDbContext db, IReadOnlyCollection<Guid> issueIds, CancellationToken ct)
    {
        var versions = await db.Reviews.Where(r => issueIds.Contains(r.IssueId))
            .GroupBy(r => r.IssueId).Select(g => new { g.Key, Version = g.Max(r => r.Version) }).ToDictionaryAsync(g => g.Key, g => g.Version, ct);
        var open = versions.Count == 0 ? [] : await db.Comments.Where(c => issueIds.Contains(c.IssueId) && c.ReviewId != null && c.ResolvedAt == null)
            .GroupBy(c => c.IssueId).Select(g => new { g.Key, All = g.Count(), Blocking = g.Count(c => c.Blocking == true) }).ToDictionaryAsync(g => g.Key, ct);
        return versions.ToDictionary(v => v.Key, v => open.TryGetValue(v.Key, out var o) ? new ReviewBrief(v.Value, o.All, o.Blocking) : new ReviewBrief(v.Value, 0, 0));
    }

    /// <summary>How many unresolved blocking findings there are, for the issues that have any, by issue key.</summary>
    public async Task<IReadOnlyDictionary<string, int>> BlockingCountsAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        if (keys.Count == 0)
        {
            return new Dictionary<string, int>();
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Issues.Where(i => keys.Contains(i.Key))
            .Join(db.Comments.Where(c => c.Blocking == true && c.ResolvedAt == null), i => i.Id, c => c.IssueId, (i, _) => i.Key)
            .GroupBy(k => k).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
    }

    /// <summary>What the findings among <paramref name="commentIds"/> say beyond their text, by comment id. The same queries however many.</summary>
    internal static async Task<IReadOnlyDictionary<Guid, Finding>> FindingsAsync(KuproDbContext db, IReadOnlyCollection<Guid> commentIds, CancellationToken ct)
    {
        var rows = commentIds.Count == 0 ? [] : await db.Comments.AsNoTracking().Where(c => commentIds.Contains(c.Id) && c.ReviewId != null).ToListAsync(ct);
        if (rows.Count == 0)
        {
            return new Dictionary<Guid, Finding>();
        }

        var quoted = rows.Where(c => c.Quote is not null).Select(c => c.IssueId).Distinct().ToList();
        var descriptions = await db.Issues.Where(i => quoted.Contains(i.Id)).Select(i => new { i.Id, i.Description }).ToDictionaryAsync(i => i.Id, i => i.Description, ct);
        var decisionIds = rows.Select(c => c.DecisionId).OfType<Guid>().Distinct().ToList();
        var about = await db.Decisions.AsNoTracking().Where(d => decisionIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        var members = await MemberRefs.ByIdAsync(db, rows.Select(c => c.ResolvedById).OfType<Guid>(), ct);
        return rows.ToDictionary(c => c.Id, c =>
        {
            var decision = c.DecisionId is { } id ? about.GetValueOrDefault(id) : null;
            return new Finding(
                c.ReviewId!.Value,
                c.Quote,
                decision is null ? null : DecisionRules.Name(decision.Number),
                [.. (c.Code ?? []).Select(CodeReferences.WithUrl)],
                c.Blocking!.Value,
                c.Quote is { } quote && !ReviewRules.IsIn(quote, descriptions.GetValueOrDefault(c.IssueId), decision),
                c.ResolvedAt is { } at ? new FindingResolution(members[c.ResolvedById!.Value], c.ResolvedVia!.Value, at, c.ResolvedReply) : null);
        });
    }

    // ---------------------------------------------------------------- writes

    /// <summary>Hands in a review, all or nothing. A quote that isn't in the version it names is refused.</summary>
    public async Task<IssueResult<SubmittedReview>> SubmitAsync(string key, SubmitReviewRequest request, CancellationToken ct)
    {
        var read = ReviewRules.Read(request);
        if (read.Error is { } invalid)
        {
            return invalid;
        }

        var review = read.Value!;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        IssueError? refused = null;
        FoundIssue issue = null!;
        var current = 0;
        // Made here, not per attempt: if the review is stored, the commit went through and only its answer was lost.
        var reviewId = Guid.CreateVersion7();
        var ids = review.Findings.Select(_ => Guid.CreateVersion7()).ToList();
        await db.Database.CreateExecutionStrategy().ExecuteAsync<object?, bool>(null, async (_, _, _) =>
        {
            db.ChangeTracker.Clear();
            refused = null;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var asked = await IssueKeys.FindOneAsync(db, key, ct);
            if (asked.Error is { } missing)
            {
                refused = missing;
                return false;
            }

            issue = asked.Value!;

            // A description's writer takes the same lock before dropping a text, so the reviewed one stays from here on.
            var locked = await db.Database.SqlQuery<Guid>(
                $"SELECT id FROM issues WHERE id = {issue.Id} AND workspace_id = {db.CurrentWorkspaceId} FOR NO KEY UPDATE").ToListAsync(ct);
            if (locked.Count == 0)
            {
                refused = await IssueKeys.MissingAsync(db, issue.Key, ct);
                return false;
            }

            var texts = await IssueService.TextsAsync(db, issue.Key, request.Version, ct);
            if (texts.Error is { } noVersion)
            {
                refused = noVersion;
                return false;
            }

            var (reviewed, now) = texts.Value;
            current = now.Number;
            var numbers = review.Findings.Select(f => f.Decision).OfType<int>().Distinct().ToList();
            var about = numbers.Count == 0 ? [] : await db.Decisions.AsNoTracking()
                .Where(d => d.IssueId == issue.Id && numbers.Contains(d.Number)).ToDictionaryAsync(d => d.Number, ct);
            refused = review.Findings.Select((f, n) => Check(f, n, issue, request.Version, reviewed, about)).FirstOrDefault(e => e is not null);
            if (refused is not null)
            {
                return false;
            }

            var at = clock.GetUtcNow();
            db.Reviews.Add(new Review
            {
                Id = reviewId,
                WorkspaceId = workspace.RequireWorkspaceId(),
                IssueId = issue.Id,
                AuthorId = workspace.MemberId,
                Via = workspace.Surface,
                Version = request.Version,
                Summary = review.Summary,
                CreatedAt = at,
            });
            foreach (var (n, finding) in review.Findings.Index())
            {
                // A microsecond apart, or the feed shows them in any order.
                db.Comments.Add(new Comment
                {
                    Id = ids[n],
                    WorkspaceId = workspace.RequireWorkspaceId(),
                    IssueId = issue.Id,
                    AuthorId = workspace.MemberId,
                    Via = workspace.Surface,
                    Body = finding.Body,
                    CreatedAt = at.AddMicroseconds(n + 1),
                    ReviewId = reviewId,
                    Blocking = finding.Blocking,
                    Quote = finding.Quote,
                    DecisionId = finding.Decision is { } number ? about[number].Id : null,
                    Code = finding.Code.Count > 0 ? finding.Code : null,
                });
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return true;
        }, async (_, _, _) => new ExecutionResult<bool>(await db.Reviews.AnyAsync(r => r.Id == reviewId, ct), true), ct);
        if (refused is not null)
        {
            return refused;
        }

        await realtime.ChangedAsync(ChangeTopic.Issue, issue.Key);
        var comments = await CommentService.LoadAsync(db, ids, ct);
        return comments.Count == ids.Count
            ? new SubmittedReview(reviewId, issue.Key, request.Version, current, review.Summary, comments)
            : await IssueKeys.MissingAsync(db, issue.Key, ct);
    }

    /// <summary>Marks a finding as dealt with, by whoever did.</summary>
    public Task<IssueResult<CommentResponse>> ResolveAsync(Guid id, string? reply, CancellationToken ct)
    {
        reply = string.IsNullOrWhiteSpace(reply) ? null : reply.Trim();
        // One time for every attempt, as the database keeps it (to the microsecond), so a retry knows its own resolution.
        var now = clock.GetUtcNow();
        var at = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        return reply?.Length > ReviewRules.MaxReply
            ? Task.FromResult<IssueResult<CommentResponse>>(new IssueError("invalid_review", $"The reply is {reply.Length} characters; the most is {ReviewRules.MaxReply}."))
            : ChangeAsync(id, resolved: false, finding =>
            {
                (finding.ResolvedById, finding.ResolvedVia, finding.ResolvedAt, finding.ResolvedReply) = (workspace.MemberId, workspace.Surface, at, reply);
            }, finding => finding.ResolvedAt == at && finding.ResolvedById == workspace.MemberId, ct);
    }

    /// <summary>Takes a resolution back.</summary>
    public Task<IssueResult<CommentResponse>> ReopenAsync(Guid id, CancellationToken ct) =>
        ChangeAsync(id, resolved: true, finding =>
            (finding.ResolvedById, finding.ResolvedVia, finding.ResolvedAt, finding.ResolvedReply) = (null, null, null, null), finding => finding.ResolvedAt is null, ct);

    /// <summary>Changes a finding that is <paramref name="resolved"/> or not. Its row is locked, so one of two resolving at once is told.</summary>
    /// <param name="isMade">Whether the finding is as this change leaves it, for a retry after a commit whose answer got lost.</param>
    private async Task<IssueResult<CommentResponse>> ChangeAsync(Guid id, bool resolved, Action<Comment> change, Func<Comment, bool> isMade, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        IssueError? refused = null;
        var committing = false;
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"SELECT id FROM comments WHERE id = {id} AND workspace_id = {db.CurrentWorkspaceId} FOR UPDATE", ct);
            var finding = await db.Comments.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (committing && finding is not null && isMade(finding))
            {
                // The commit before this retry went through, and only its answer got lost.
                return;
            }

            refused = finding is null ? new IssueError("comment_not_found", $"No comment {id}.")
                : finding.ReviewId is null ? new IssueError("not_a_finding", "Only a review's finding can be resolved or reopened, and this is a comment.")
                : finding.ResolvedAt is null && resolved ? new IssueError("finding_not_resolved", "This finding is open already.")
                : finding.ResolvedAt is not null && !resolved ? new IssueError("finding_resolved", "This finding is resolved already. Reopen it first to resolve it another way.")
                : null;
            if (refused is null)
            {
                change(finding!);
                await db.SaveChangesAsync(ct);
                committing = true;
                await tx.CommitAsync(ct);
            }
        });
        if (refused is not null)
        {
            return refused;
        }

        if ((await CommentService.LoadAsync(db, [id], ct)).SingleOrDefault() is not { } response)
        {
            return new IssueError("comment_not_found", $"No comment {id}.");
        }

        await realtime.ChangedAsync(ChangeTopic.Issue, response.IssueKey);
        return response;
    }

    private static IssueError? Check(FindingContent finding, int index, FoundIssue issue, int version, IssueVersion reviewed, Dictionary<int, Decision> about)
    {
        var decision = finding.Decision is { } number ? about.GetValueOrDefault(number) : null;
        if (finding.Decision is { } asked && decision is null)
        {
            return new IssueError("decision_not_found", $"findings[{index}]: {issue.Key} has no decision {DecisionRules.Name(asked)}.");
        }

        if (finding.Quote is not { } quote || ReviewRules.IsIn(quote, reviewed.Body, decision))
        {
            return null;
        }

        var where = decision is null ? "" : $" or in {DecisionRules.Name(decision.Number)}";
        return new IssueError("quote_not_found", reviewed.Number == version
            ? $"findings[{index}]: that quote isn't in version {version}{where}. Copy it exactly, or leave quote out when the finding is about something missing."
            : $"findings[{index}]: that quote isn't in version {reviewed.Number}{where}. Version {version}'s text wasn't kept, because its writer changed it within minutes. Read the issue again and send the review for its current version.");
    }
}
