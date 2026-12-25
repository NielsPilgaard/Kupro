using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Kupro.Api.Data;
using Kupro.Api.Features.Feedback;
using Kupro.Api.Features.Imports;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Sprints;
using Kupro.Api.Features.Workspaces;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Kupro.Api.Features.Issues;

/// <summary>Permanent delete of an issue and its sub-issues (task 060, ADR-008).</summary>
public sealed partial class IssueService
{
    public const int MaxDeletionBlockers = 50;

    /// <summary>What a delete would take and what stops it, for the confirmation.</summary>
    public async Task<IssueResult<IssueDeletionCheck>> CheckDeletionAsync(string key, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await FindAsync(db, key, ct) is not { } root)
        {
            return await MissingAsync(key, ct);
        }

        var tree = await TreeAsync(db, root, ct);
        if (tree.Count == 0)
        {
            return await MissingAsync(key, ct);
        }

        var ids = tree.ConvertAll(i => i.Id);
        var blockers = await BlockersAsync(db, tree, ct);
        var pasted = await PastedFilesAsync(db, ids, ct);
        // The unmasked feedback screenshot goes too, but only those who can see it are told it is there (task 047 D2).
        var seesOwnerOnly = workspace.Role == WorkspaceRole.Owner && workspace.WebSession;
        return new IssueDeletionCheck(
            tree[0].Key,
            tree.Count - 1,
            await db.Comments.CountAsync(c => ids.Contains(c.IssueId), ct),
            await db.Attachments.CountAsync(a => a.IssueId != null && ids.Contains(a.IssueId.Value) && (seesOwnerOnly || !a.OwnerOnly), ct) + pasted.Count,
            blockers.Count,
            [.. blockers.Take(MaxDeletionBlockers)],
            VersionOf(tree));
    }

    /// <summary>Deletes the issue, and its sub-issues when <paramref name="withSubIssues"/> says so. Null when it is gone.</summary>
    /// <param name="key">The issue.</param>
    /// <param name="withSubIssues">Also delete everything under it.</param>
    /// <param name="version">From the check the caller agreed to: other sub-issues than then stop the delete. Null skips that.</param>
    /// <param name="ct">Cancellation token.</param>
    public Task<IssueError?> DeleteAsync(string key, bool withSubIssues, string? version, CancellationToken ct) =>
        DeleteWithAsync(key, withSubIssues, version, alongside: null, ct);

    /// <summary>
    /// A delete that commits together with another feature's write, which gets the locked issue's id and stops the delete
    /// by returning an error: undoing a meeting's new issue. That is allowed whoever counts as the issue's creator.
    /// </summary>
    internal async Task<IssueError?> DeleteWithAsync(
        string key, bool withSubIssues, string? version, Func<KuproDbContext, Guid, Task<IssueError?>>? alongside, CancellationToken ct)
    {
        IssueResult<Deleted> result;
        Deleted? tried = null;
        try
        {
            result = await InWriteAsync(async db =>
            {
                var applied = await ApplyDeleteAsync(db, key, withSubIssues, version, alongside, ct);
                // The connection was lost after an earlier try committed: gone because of us, so the files still have to go.
                if (applied.Error?.Code == "issue_not_found" && tried is { } done && await db.IssueDeletions.AnyAsync(d => d.Id == done.TraceId, ct))
                {
                    return done;
                }

                tried = applied.Value ?? tried;
                return applied;
            }, ct);
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation)
        {
            // Something was added after the check. Nothing is deleted.
            return ex.TableName is "time_entries" or "time_entry_changes" ? HasTime([key]) : ChangedMeanwhile(key);
        }

        if (result.Error is { } error)
        {
            return error.Code == "issue_not_found" ? await MissingAsync(key, ct) : error;
        }

        // It is committed: a caller that hangs up now must not leave files behind.
        await attachments.DeleteStoredAsync(result.Value!.Files, CancellationToken.None);
        await realtime.IssuesDeletedAsync(result.Value.Keys);
        return null;
    }

    /// <summary>The answer for a key that leads nowhere. If the issue was deleted, it says by whom and when.</summary>
    public async Task<IssueError> MissingAsync(string key, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var normalized = NormalizeKey(key);
        var trace = await db.IssueDeletions.AsNoTracking().Where(d => d.Key == normalized)
            .OrderByDescending(d => d.DeletedAt).FirstOrDefaultAsync(ct);
        if (trace is null)
        {
            return IssueError.NotFound(key);
        }

        var by = (await MemberRefs.ByIdAsync(db, [trace.DeletedById], ct))[trace.DeletedById];
        return IssueError.NotFound(key) with
        {
            Detail = $"{trace.Key} was deleted by {by.Name} on {SprintService.LocalDay(trace.DeletedAt):yyyy-MM-dd}.",
            Deletion = new IssueDeletionTrace(trace.Key, by, trace.Via, trace.DeletedAt),
        };
    }

    private async Task<IssueResult<Deleted>> ApplyDeleteAsync(
        KuproDbContext db, string key, bool withSubIssues, string? version, Func<KuproDbContext, Guid, Task<IssueError?>>? alongside, CancellationToken ct)
    {
        if (await FindAsync(db, key, ct) is not { } root)
        {
            return IssueError.NotFound(key);
        }

        // Sprints before issues, like every write. An issue that left a sprint still has ledger rows in it.
        var expected = (await TreeAsync(db, root, ct)).ConvertAll(i => i.Id);
        var sprints = db.Issues.Where(i => expected.Contains(i.Id) && i.SprintId != null).Select(i => i.SprintId!.Value)
            .Union(db.SprintLedger.Where(l => expected.Contains(l.IssueId)).Select(l => l.SprintId));
        var sprintIds = await sprints.ToListAsync(ct);
        await SprintLedger.LockSprintsAsync(db, sprintIds, ct);
        await db.Database.ExecuteSqlAsync(
            $"SELECT id FROM issues WHERE id = ANY({expected}) AND workspace_id = {db.CurrentWorkspaceId} ORDER BY id FOR UPDATE", ct);

        // Read again under the locks: the caller agreed to lose what was there, not what has been added since.
        var tree = await TreeAsync(db, root, ct);
        if (tree.Count == 0)
        {
            return IssueError.NotFound(key);
        }

        // Into and out of another sprint since leaves ledger rows in one that isn't locked, and could close meanwhile.
        if (!tree.Select(i => i.Id).ToHashSet().SetEquals(expected) || (version is not null && version != VersionOf(tree))
            || (await sprints.ToListAsync(ct)).Exists(s => !sprintIds.Contains(s)))
        {
            return ChangedMeanwhile(tree[0].Key);
        }

        var blockers = await BlockersAsync(db, tree, ct);
        if (alongside is not null)
        {
            blockers.RemoveAll(b => b.Kind == DeletionBlockerKind.NotCreator);
        }

        if (Refusal(tree, blockers, withSubIssues) is { } refusal)
        {
            return refusal;
        }

        if (alongside is not null && await alongside(db, root) is { } alongsideError)
        {
            return alongsideError;
        }

        return await RemoveAsync(db, tree, ct);
    }

    private async Task<Deleted> RemoveAsync(KuproDbContext db, List<DoomedIssue> tree, CancellationToken ct)
    {
        var ids = tree.ConvertAll(i => i.Id);
        var now = clock.GetUtcNow();
        var traces = tree.ConvertAll(i => new IssueDeletion
        {
            Id = Guid.CreateVersion7(),
            WorkspaceId = workspace.RequireWorkspaceId(),
            Key = i.Key,
            DeletedById = workspace.MemberId,
            Via = workspace.Surface,
            DeletedAt = now,
        });
        db.IssueDeletions.AddRange(traces);
        await db.SaveChangesAsync(ct);

        // Attachments don't cascade: their rows would outlive the issue as orphans.
        var files = await db.Attachments.Where(a => a.IssueId != null && ids.Contains(a.IssueId.Value)).Select(a => a.Id).ToListAsync(ct);
        files.AddRange(await PastedFilesAsync(db, ids, ct));
        await db.Attachments.Where(a => files.Contains(a.Id)).ExecuteDeleteAsync(ct);

        // A re-run needs the row to know the item was here, but not the title and text it last had.
        await db.ImportedItems
            .Where(i => (i.EntityKind == ImportedEntityKind.Issue && ids.Contains(i.EntityId)) || (i.EntityKind == ImportedEntityKind.Attachment && files.Contains(i.EntityId)))
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.LastValues, (string?)null), ct);

        var ownAgain = await FeedbackUpdates.ForgetAsync(db, workspace.RequireWorkspaceId(), ids, ct);

        // The parent link restricts, so within the set it goes first. The rest cascades (see the entity configurations).
        await db.Issues.Where(i => ids.Contains(i.Id)).ExecuteUpdateAsync(s => s.SetProperty(i => i.ParentId, (Guid?)null), ct);
        await db.Issues.Where(i => ids.Contains(i.Id)).ExecuteDeleteAsync(ct);
        await feedback.ChangedAsync(db, ownAgain, ct);
        return new Deleted(traces[0].Id, tree.ConvertAll(i => i.Key), files);
    }

    /// <summary>
    /// Files pasted into the text before the issue existed belong to no issue (task 008). They go too when whoever wrote
    /// the text uploaded them and no other issue or comment shows them.
    /// </summary>
    private static async Task<List<Guid>> PastedFilesAsync(KuproDbContext db, List<Guid> ids, CancellationToken ct)
    {
        const string Reference = "attachment:";
        var texts = await db.Issues.Where(i => ids.Contains(i.Id) && i.Description!.Contains(Reference)).Select(i => new { Author = i.CreatedById, Text = i.Description! })
            .Concat(db.Comments.Where(c => ids.Contains(c.IssueId) && c.Body.Contains(Reference)).Select(c => new { Author = c.AuthorId, Text = c.Body }))
            .ToListAsync(ct);
        var pasted = texts.SelectMany(t => AttachmentReference().Matches(t.Text).Select(m => (Id: Guid.Parse(m.Groups[1].ValueSpan), t.Author))).ToHashSet();
        var pastedIds = pasted.Select(p => p.Id).Distinct().ToList();
        if (pastedIds.Count == 0)
        {
            return [];
        }

        var loose = (await db.Attachments.Where(a => a.IssueId == null && pastedIds.Contains(a.Id)).Select(a => new { a.Id, a.UploadedById }).ToListAsync(ct))
            .Where(f => pasted.Contains((f.Id, f.UploadedById))).Select(f => f.Id).ToList();
        if (loose.Count == 0)
        {
            return [];
        }

        // The ID can be written in either case.
        var references = loose.ConvertAll(id => $"%{Reference}{id}%");
        var elsewhere = await db.Issues.Where(i => !ids.Contains(i.Id) && references.Any(r => EF.Functions.ILike(i.Description!, r))).Select(i => i.Description!)
            .Concat(db.Comments.Where(c => !ids.Contains(c.IssueId) && references.Any(r => EF.Functions.ILike(c.Body, r))).Select(c => c.Body))
            .ToListAsync(ct);
        return loose.FindAll(id => !elsewhere.Exists(t => t.Contains(Reference + id, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Which issues these are, whatever their order.</summary>
    private static string VersionOf(List<DoomedIssue> tree) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(',', tree.Select(i => i.Id).Order()))))[..32];

    /// <summary>The issue first, then everything under it.</summary>
    private static async Task<List<DoomedIssue>> TreeAsync(KuproDbContext db, Guid root, CancellationToken ct)
    {
        var tree = await db.Issues.AsNoTracking().Where(i => i.Id == root)
            .Select(i => new DoomedIssue(i.Id, i.Key, i.SprintId, i.CreatedById)).ToListAsync(ct);
        var edge = tree;
        while (edge.Count > 0)
        {
            var parents = edge.ConvertAll(i => (Guid?)i.Id);
            edge = await db.Issues.AsNoTracking().Where(i => parents.Contains(i.ParentId)).OrderBy(i => i.Key)
                .Select(i => new DoomedIssue(i.Id, i.Key, i.SprintId, i.CreatedById)).ToListAsync(ct);
            tree.AddRange(edge);
        }

        return tree;
    }

    private async Task<List<DeletionBlocker>> BlockersAsync(KuproDbContext db, List<DoomedIssue> tree, CancellationToken ct)
    {
        var ids = tree.ConvertAll(i => i.Id);
        // An entry that was deleted left its history, which is a record too (ADR-021).
        var timed = (await db.TimeEntries.Where(e => ids.Contains(e.IssueId)).Select(e => e.IssueId)
            .Union(db.TimeEntryChanges.Where(c => ids.Contains(c.IssueId)).Select(c => c.IssueId)).ToListAsync(ct)).ToHashSet();
        var closed = db.Sprints.Where(s => s.State == SprintState.Closed).Select(s => s.Id);
        var reported = (await db.Issues.Where(i => ids.Contains(i.Id) && i.SprintId != null && closed.Contains(i.SprintId.Value)).Select(i => i.Id)
            .Union(db.SprintLedger.Where(l => ids.Contains(l.IssueId) && closed.Contains(l.SprintId)).Select(l => l.IssueId)).ToListAsync(ct)).ToHashSet();

        var creators = tree.Select(i => i.CreatedById).Distinct().ToList();
        var agents = await db.Members.Where(m => creators.Contains(m.Id) && m.Kind == MemberKind.Agent).ToDictionaryAsync(m => m.Id, m => m.UserId, ct);

        var me = new Deleter(workspace.MemberId, workspace.UserId, workspace.Role, workspace.AgentName is not null);
        var blockers = new List<DeletionBlocker>();
        foreach (var issue in tree)
        {
            if (!IssueDeletionRules.MayDelete(me, new IssueOrigin(issue.CreatedById, agents.GetValueOrDefault(issue.CreatedById))))
            {
                blockers.Add(new DeletionBlocker(DeletionBlockerKind.NotCreator, issue.Key));
            }

            if (timed.Contains(issue.Id))
            {
                blockers.Add(new DeletionBlocker(DeletionBlockerKind.Time, issue.Key));
            }

            if (reported.Contains(issue.Id))
            {
                blockers.Add(new DeletionBlocker(DeletionBlockerKind.ClosedSprint, issue.Key));
            }
        }

        return blockers;
    }

    private static IssueError? Refusal(List<DoomedIssue> tree, List<DeletionBlocker> blockers, bool withSubIssues)
    {
        List<string> Keys(DeletionBlockerKind kind) => blockers.Where(b => b.Kind == kind).Select(b => b.IssueKey).ToList();
        return Keys(DeletionBlockerKind.NotCreator) is { Count: > 0 } others
                ? new IssueError("not_issue_creator", $"You can delete only issues you created, and someone else created {Listed(others)}. An Owner can delete any issue.")
            : tree.Count > 1 && !withSubIssues
                ? new IssueError("issue_has_sub_issues", $"{tree[0].Key} has {tree.Count - 1} sub-issues. Set withSubIssues to delete them too, or move them out first.")
            : Keys(DeletionBlockerKind.Time) is { Count: > 0 } timed ? HasTime(timed)
            : Keys(DeletionBlockerKind.ClosedSprint) is { Count: > 0 } reported
                ? new IssueError("issue_in_closed_sprint", $"Part of a closed sprint's report: {Listed(reported)}. Set the issue to Canceled instead.")
            : null;
    }

    private static IssueError HasTime(IReadOnlyList<string> keys) =>
        new("issue_has_time", $"Time is or was logged on {Listed(keys)}, and time records are kept. Set the issue to Canceled instead.");

    private static IssueError ChangedMeanwhile(string key) =>
        new("issue_conflict", $"{key} or its sub-issues changed while it was being deleted. Look at it again, then retry.");

    private static string Listed(IReadOnlyList<string> keys) =>
        string.Join(", ", keys.Take(5)) + (keys.Count > 5 ? $" and {keys.Count - 5} more" : "");

    private static async Task<Guid?> FindAsync(KuproDbContext db, string key, CancellationToken ct) =>
        (await IssueKeys.ResolveAsync(db, [key], ct)).Values.SingleOrDefault() is { } found
            ? await db.Issues.Where(i => i.Key == found).Select(i => (Guid?)i.Id).SingleOrDefaultAsync(ct)
            : null;

    [GeneratedRegex(@"attachment:([0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})")]
    private static partial Regex AttachmentReference();

    private sealed record DoomedIssue(Guid Id, string Key, Guid? SprintId, Guid CreatedById);

    private sealed record Deleted(Guid TraceId, IReadOnlyList<string> Keys, IReadOnlyList<Guid> Files);
}
