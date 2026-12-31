using Kupro.Api.Data;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Realtime;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Comments;

/// <summary>Comments on issues (task 008). Owns Comment; anyone in the workspace may comment, only the author edits.</summary>
public sealed class CommentService(
    IDbContextFactory<KuproDbContext> dbFactory, WorkspaceContext workspace, RealtimeEvents realtime, TimeProvider clock)
{
    public async Task<IssueResult<CommentResponse>> AddAsync(string key, CommentRequest request, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var asked = await IssueKeys.FindOneAsync(db, key, ct);
        if (asked.Error is { } missing)
        {
            return missing;
        }

        var issue = asked.Value!;

        var comment = new Comment
        {
            Id = Guid.CreateVersion7(),
            WorkspaceId = workspace.RequireWorkspaceId(),
            IssueId = issue.Id,
            AuthorId = workspace.MemberId,
            Via = workspace.Surface,
            Body = request.Body.Trim(),
            ProposalId = workspace.ProposalId,
            CreatedAt = clock.GetUtcNow(),
        };
        db.Comments.Add(comment);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IssueDeletions.IssueIsGone(ex))
        {
            return await IssueKeys.MissingAsync(db, issue.Key, ct);
        }

        await realtime.ChangedAsync(ChangeTopic.Issue, issue.Key);
        return (await GetAsync(db, comment.Id, ct))!;
    }

    public async Task<IssueResult<CommentResponse>> UpdateAsync(Guid id, CommentRequest request, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var comment = await db.Comments.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (AuthorCheck(comment, id) is { } error)
        {
            return error;
        }

        comment!.Body = request.Body.Trim();
        comment.EditedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        var response = (await GetAsync(db, id, ct))!;
        await realtime.ChangedAsync(ChangeTopic.Issue, response.IssueKey);
        return response;
    }

    public async Task<IssueError?> DeleteAsync(Guid id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var comment = await db.Comments.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (AuthorCheck(comment, id) is { } error)
        {
            return error;
        }

        var key = await db.Issues.Where(i => i.Id == comment!.IssueId).Select(i => i.Key).SingleAsync(ct);
        db.Comments.Remove(comment!);
        await db.SaveChangesAsync(ct);
        await realtime.ChangedAsync(ChangeTopic.Issue, key);
        return null;
    }

    /// <summary>A review an import writes, as <see cref="AddImported"/> does a comment.</summary>
    internal void AddImportedReview(KuproDbContext db, Guid id, Guid issueId, Guid authorId, int version, string summary, DateTimeOffset createdAt, string? sourceAuthor) =>
        db.Reviews.Add(new Review
        {
            Id = id,
            WorkspaceId = workspace.RequireWorkspaceId(),
            IssueId = issueId,
            AuthorId = authorId,
            Via = Surface.Import,
            Version = version,
            Summary = summary,
            CreatedAt = createdAt,
            SourceAuthor = sourceAuthor,
        });

    /// <summary>
    /// A comment an import writes, with the source's author and times (ADR-019 History). Added to the caller's context, so
    /// it commits with the import's batch; the import sends one realtime event per batch.
    /// </summary>
    internal Comment AddImported(KuproDbContext db, Guid id, Guid issueId, Guid authorId, string body, DateTimeOffset createdAt, DateTimeOffset? editedAt, string? sourceAuthor)
    {
        var comment = new Comment
        {
            Id = id,
            WorkspaceId = workspace.RequireWorkspaceId(),
            IssueId = issueId,
            AuthorId = authorId,
            Via = Surface.Import,
            Body = body,
            CreatedAt = createdAt,
            EditedAt = editedAt > createdAt ? editedAt : null,
            SourceAuthor = sourceAuthor,
        };
        db.Comments.Add(comment);
        return comment;
    }

    private IssueError? AuthorCheck(Comment? comment, Guid id) =>
        comment is null ? new IssueError("comment_not_found", $"No comment {id}.")
        : comment.AuthorId != workspace.MemberId ? new IssueError("not_comment_author", "Only the author can change a comment.")
        : comment.ReviewId is not null ? new IssueError("finding_submitted", "A review's finding can't be changed or deleted once it is handed in. Resolve it instead.")
        : null;

    private static async Task<CommentResponse?> GetAsync(KuproDbContext db, Guid id, CancellationToken ct) =>
        (await LoadAsync(db, [id], ct)).SingleOrDefault();

    /// <summary>The comments that exist among <paramref name="ids"/>, in that order.</summary>
    internal static async Task<IReadOnlyList<CommentResponse>> LoadAsync(KuproDbContext db, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var rows = await db.Comments.AsNoTracking().Where(c => ids.Contains(c.Id))
            .Select(c => new CommentResponse(
                c.Id,
                db.Issues.Where(i => i.Id == c.IssueId).Select(i => i.Key).First(),
                db.Members.Where(m => m.Id == c.AuthorId)
                    .Select(m => new MemberRef(
                        m.Id,
                        m.Kind == MemberKind.Agent
                            ? m.AgentName!
                            : m.DisplayName ?? db.Users.Where(u => u.Id == m.UserId).Select(u => u.DisplayName).FirstOrDefault()!,
                        m.Kind))
                    .First(),
                c.Via,
                c.Body,
                c.CreatedAt,
                c.EditedAt,
                db.Reviews.Where(r => r.Id == c.ReviewId).Select(r => (int?)r.Version).FirstOrDefault(),
                null))
            .ToDictionaryAsync(c => c.Id, ct);
        var findings = await ReviewService.FindingsAsync(db, [.. rows.Values.Where(c => c.ReviewedVersion is not null).Select(c => c.Id)], ct);
        return [.. ids.Where(rows.ContainsKey).Select(id => rows[id] with { Finding = findings.GetValueOrDefault(id) })];
    }
}
