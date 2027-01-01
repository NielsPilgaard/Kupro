using Kupro.Api.Data;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Realtime;
using Kupro.Api.Features.Workspaces;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Imports;

/// <summary>A record the import didn't create that points at one of its issues. Undo waits until it is moved or deleted, or a proposal is reviewed.</summary>
/// <param name="Kind"><c>comment</c>, <c>attachment</c>, <c>relation</c>, <c>child</c>, <c>proposal</c>, <c>review</c> or <c>time</c>.</param>
public sealed record UndoBlocker(string Kind, string IssueKey, Guid Id);

/// <summary>What undoing would lose and what stands in its way. Lists stop at <see cref="ImportService.MaxListed"/>; the counts don't.</summary>
public sealed record ImportUndoCheck(int EditedCount, IReadOnlyList<string> Edited, int BlockerCount, IReadOnlyList<UndoBlocker> Blockers);

/// <summary>Undo's answer: done, or refused with the check that says why.</summary>
public sealed record ImportUndoResult(bool Undone, ImportUndoCheck Check, int Issues);

/// <summary>Undo and Finish (ADR-019 Re-runs and conflicts), the two ways an import ends, and deleting one that left nothing.</summary>
public sealed partial class ImportService
{
    public const int MaxListed = 50;

    /// <summary>The warning before Undo: issues edited in Kupro since, and records that block it.</summary>
    public async Task<IssueResult<ImportUndoCheck>> CheckUndoAsync(Guid importId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await UndoRefusedAsync(db, importId, ct) is { } error)
        {
            return error;
        }

        return await CheckAsync(db, importId, ct);
    }

    /// <summary>
    /// Deletes what the import created: issues with their history, its comments and files, and the sprints, labels,
    /// milestones, projects and placeholders it made that nothing else uses now. Refused while a record it didn't make
    /// points at one of its issues, so nothing outside the import is lost.
    /// </summary>
    public async Task<IssueResult<ImportUndoResult>> UndoAsync(Guid importId, CancellationToken ct)
    {
        var workspaceId = workspace.RequireWorkspaceId();
        List<Guid> files = [];
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            // Locks the import row before looking at its runs: a run takes it FOR SHARE as it starts, so it is either
            // seen here as running, or waits and then finds the import undone.
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM imports WHERE id = {importId} FOR UPDATE", ct);
            if (await UndoRefusedAsync(db, importId, ct) is { } error)
            {
                return (IssueResult<ImportUndoResult>)error;
            }

            // The imported time entries too, as an edit locks them: one committed before shows in the check, one after
            // waits and then finds its entry gone.
            await db.Database.ExecuteSqlAsync($"""
                SELECT 1 FROM time_entries WHERE id IN (
                    SELECT entity_id FROM imported_items WHERE import_id = {importId} AND source_kind = {ImportedKinds.Worklog})
                ORDER BY id FOR UPDATE
                """, ct);
            // The issues, so nothing can be added to one between the check and the delete: a review, a comment or a file
            // committed before shows in the check, one after waits and then finds its issue gone.
            await db.Database.ExecuteSqlAsync($"""
                SELECT 1 FROM issues WHERE id IN (
                    SELECT entity_id FROM imported_items WHERE import_id = {importId} AND source_kind = {ImportedKinds.Item})
                ORDER BY id FOR UPDATE
                """, ct);
            // And the imported findings, as resolving or reopening one locks it.
            await db.Database.ExecuteSqlAsync($"""
                SELECT 1 FROM comments WHERE review_id IS NOT NULL AND id IN (
                    SELECT entity_id FROM imported_items WHERE import_id = {importId} AND source_kind = {ImportedKinds.Comment})
                ORDER BY id FOR UPDATE
                """, ct);
            var check = await CheckAsync(db, importId, ct);
            if (check.BlockerCount > 0)
            {
                return new ImportUndoResult(false, check, 0);
            }

            files = await Ours(db, importId, ImportedKinds.Attachment).ToListAsync(ct);
            var issueCount = await DeleteCreatedAsync(db, workspaceId, importId, ct);
            await db.WorkspaceImports.Where(i => i.Id == importId).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.State, ImportState.Undone)
                .SetProperty(i => i.AutoSync, false)
                .SetProperty(i => i.EncryptedToken, (string?)null)
                .SetProperty(i => i.FinishedAt, clock.GetUtcNow()), ct);
            await tx.CommitAsync(ct);
            return new ImportUndoResult(true, check, issueCount);
        });

        if (result.Value is { Undone: true })
        {
            // The rows are gone, so the files go even if the caller hung up. One that fails to delete only costs storage.
            await attachments.DeleteStoredAsync(files, CancellationToken.None);
            await snapshots.DeleteAsync(workspaceId, importId, CancellationToken.None);
            await realtime.ChangedAsync(ChangeTopic.Issue);
            await realtime.ChangedAsync(ChangeTopic.Plan);
        }

        return result;
    }

    /// <summary>Ends the import: no more runs or auto-sync, and the source token is deleted. Aliases and history stay.</summary>
    public async Task<IssueResult<WorkspaceImport>> FinishAsync(Guid importId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            // As in undo: locked first, so a run starting now is seen or waits.
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM imports WHERE id = {importId} FOR UPDATE", ct);
            if (await ClosedAsync(db, importId, ct) is { } error)
            {
                return (IssueResult<WorkspaceImport>)error;
            }

            var import = await db.WorkspaceImports.SingleAsync(i => i.Id == importId, ct);
            import.State = ImportState.Finished;
            import.AutoSync = false;
            import.EncryptedToken = null;
            import.FinishedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);

            // Before the commit, as in delete: if storage fails, the import is still active and Finish can be tried again.
            await snapshots.DeleteAsync(import.WorkspaceId, importId, ct);
            await tx.CommitAsync(ct);
            return (IssueResult<WorkspaceImport>)import;
        });
    }

    /// <summary>
    /// Deletes an import that left nothing in the workspace: a setup nobody finished, a run that failed before it created
    /// anything, or an undone one. Its token, files and runs go with it, and a dry run in progress stops. Null when done.
    /// </summary>
    public async Task<IssueError?> DeleteAsync(Guid importId, CancellationToken ct)
    {
        var workspaceId = workspace.RequireWorkspaceId();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var refused = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            // As in undo: locked first, so a run starting now is seen or waits, and then finds the import gone.
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM imports WHERE id = {importId} FOR UPDATE", ct);
            if (!await db.WorkspaceImports.AnyAsync(i => i.Id == importId, ct))
            {
                return NotFound(importId);
            }

            if (await CommittingAsync(db, importId, ct))
            {
                return Busy;
            }

            if (await Kept(db).AnyAsync(i => i.Id == importId, ct))
            {
                return new IssueError("import_has_records", "This import created records that are still here. Undo it first.");
            }

            await db.WorkspaceImports.Where(i => i.Id == importId).ExecuteDeleteAsync(ct);

            // Before the commit: if storage fails, the import is still here and the delete can be tried again.
            await snapshots.DeleteAsync(workspaceId, importId, ct);
            await tx.CommitAsync(ct);
            return (IssueError?)null;
        });
        if (refused is not null)
        {
            return refused;
        }

        // A dry run that stores its snapshot after this finds the import gone and removes it (ImportJob).
        await signal.StopAsync(importId);
        return null;
    }

    /// <summary>
    /// Imports that can't be deleted: something they created is still here, or they are about to create it. A row alone
    /// doesn't count, because it stays when its issue is deleted. One subquery per kind, so each can use its table's key.
    /// </summary>
    private static IQueryable<WorkspaceImport> Kept(KuproDbContext db) =>
        db.WorkspaceImports.AsNoTracking().Where(i =>
            db.ImportedItems.Any(r => r.ImportId == i.Id && r.EntityKind == ImportedEntityKind.Issue && db.Issues.Any(e => e.Id == r.EntityId))
            || db.ImportedItems.Any(r => r.ImportId == i.Id && r.EntityKind == ImportedEntityKind.Project && db.Projects.Any(e => e.Id == r.EntityId))
            || db.ImportedItems.Any(r => r.ImportId == i.Id && r.EntityKind == ImportedEntityKind.Member && db.Members.Any(e => e.Id == r.EntityId))
            || db.ImportedItems.Any(r => r.ImportId == i.Id && r.EntityKind == ImportedEntityKind.Label && db.Labels.Any(e => e.Id == r.EntityId))
            || db.ImportedItems.Any(r => r.ImportId == i.Id && r.EntityKind == ImportedEntityKind.Milestone && db.Milestones.Any(e => e.Id == r.EntityId))
            || db.ImportedItems.Any(r => r.ImportId == i.Id && r.EntityKind == ImportedEntityKind.Sprint && db.Sprints.Any(e => e.Id == r.EntityId))
            || db.ImportedItems.Any(r => r.ImportId == i.Id && r.EntityKind == ImportedEntityKind.Comment && db.Comments.Any(e => e.Id == r.EntityId))
            || db.ImportedItems.Any(r => r.ImportId == i.Id && r.EntityKind == ImportedEntityKind.Review && db.Reviews.Any(e => e.Id == r.EntityId))
            || db.ImportedItems.Any(r => r.ImportId == i.Id && r.EntityKind == ImportedEntityKind.Attachment && db.Attachments.Any(e => e.Id == r.EntityId))
            || db.ImportedItems.Any(r => r.ImportId == i.Id && r.EntityKind == ImportedEntityKind.Relation && db.IssueRelations.Any(e => e.Id == r.EntityId))
            || db.ImportedItems.Any(r => r.ImportId == i.Id && r.EntityKind == ImportedEntityKind.TimeEntry && db.TimeEntries.Any(e => e.Id == r.EntityId))
            || db.ImportRuns.Any(r => r.ImportId == i.Id && r.Kind == ImportRunKind.Commit && (r.State == ImportRunState.Queued || r.State == ImportRunState.Running)));

    private static Task<bool> CommittingAsync(KuproDbContext db, Guid importId, CancellationToken ct) =>
        db.ImportRuns.AnyAsync(r => r.ImportId == importId && r.Kind == ImportRunKind.Commit && (r.State == ImportRunState.Queued || r.State == ImportRunState.Running), ct);

    private static IssueError Busy => new("import_busy", "A run of this import is in progress. Try again when it has finished.");

    /// <summary>Why this import can't take a file now, or null. <see cref="UploadAsync"/> checks again once it has the file.</summary>
    public async Task<IssueError?> UploadRefusedAsync(Guid importId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await ClosedAsync(db, importId, ct);
    }

    /// <summary>Only an active import with no run in progress can finish or take a new file: a run would write under the change.</summary>
    private static async Task<IssueError?> ClosedAsync(KuproDbContext db, Guid importId, CancellationToken ct) =>
        await StateAsync(db, importId, ct) switch
        {
            null => NotFound(importId),
            ImportState.Active => await CommittingAsync(db, importId, ct) ? Busy : null,
            _ => new IssueError("import_closed", "This import is finished or undone."),
        };

    /// <summary>A finished import can be undone too: Finish keeps the rows that say what it created.</summary>
    private static async Task<IssueError?> UndoRefusedAsync(KuproDbContext db, Guid importId, CancellationToken ct) =>
        await StateAsync(db, importId, ct) switch
        {
            null => NotFound(importId),
            ImportState.Undone => new IssueError("import_closed", "This import is already undone."),
            _ => await CommittingAsync(db, importId, ct) ? Busy : null,
        };

    private static Task<ImportState?> StateAsync(KuproDbContext db, Guid importId, CancellationToken ct) =>
        db.WorkspaceImports.Where(i => i.Id == importId).Select(i => (ImportState?)i.State).SingleOrDefaultAsync(ct);

    private static IQueryable<Guid> Ours(KuproDbContext db, Guid importId, string kind) =>
        db.ImportedItems.Where(i => i.ImportId == importId && i.SourceKind == kind).Select(i => i.EntityId);

    private static async Task<ImportUndoCheck> CheckAsync(KuproDbContext db, Guid importId, CancellationToken ct)
    {
        var issues = Ours(db, importId, ImportedKinds.Item);
        var keyOf = db.Issues.AsNoTracking();

        // Edited in Kupro: anything the feed holds for these issues that didn't come through the import.
        var edited = db.Activity.AsNoTracking().Where(a => issues.Contains(a.IssueId) && a.Via != Surface.Import).Select(a => a.IssueId).Distinct();
        var editedKeys = await keyOf.Where(i => edited.Contains(i.Id)).OrderBy(i => i.Key).Select(i => i.Key).Take(MaxListed).ToListAsync(ct);

        // Also an imported finding someone resolved or reopened in Kupro: their answer to it would go. Only one that came
        // in resolved has last values.
        var comments = db.Comments.AsNoTracking()
            .Where(c => issues.Contains(c.IssueId) && ((c.ReviewId == null && !Ours(db, importId, ImportedKinds.Comment).Contains(c.Id))
                || (c.ResolvedVia != null && c.ResolvedVia != Surface.Import)
                || (c.ResolvedAt == null && db.ImportedItems.Any(r => r.ImportId == importId && r.SourceKind == ImportedKinds.Comment && r.EntityId == c.Id && r.LastValues != null))))
            .Join(keyOf, c => c.IssueId, i => i.Id, (c, i) => new BlockerRow { Kind = "comment", IssueKey = i.Key, Id = c.Id });
        // One handed in here, whose findings go without saying.
        var reviews = db.Reviews.AsNoTracking().Where(r => issues.Contains(r.IssueId) && !Ours(db, importId, ImportedKinds.Comment).Contains(r.Id))
            .Join(keyOf, r => r.IssueId, i => i.Id, (r, i) => new BlockerRow { Kind = "review", IssueKey = i.Key, Id = r.Id });
        var files = db.Attachments.AsNoTracking().Where(a => a.IssueId != null && issues.Contains(a.IssueId.Value) && !Ours(db, importId, ImportedKinds.Attachment).Contains(a.Id))
            .Join(keyOf, a => a.IssueId, i => i.Id, (a, i) => new BlockerRow { Kind = "attachment", IssueKey = i.Key, Id = a.Id });
        var relations = db.IssueRelations.AsNoTracking()
            .Where(r => (issues.Contains(r.SourceId) || issues.Contains(r.TargetId)) && !Ours(db, importId, ImportedKinds.Relation).Contains(r.Id))
            .Join(keyOf, r => r.SourceId, i => i.Id, (r, i) => new BlockerRow { Kind = "relation", IssueKey = i.Key, Id = r.Id });
        var children = keyOf.Where(i => i.ParentId != null && issues.Contains(i.ParentId.Value) && !issues.Contains(i.Id))
            .Select(i => new BlockerRow { Kind = "child", IssueKey = i.Key, Id = i.Id });
        // Heard in a meeting and not reviewed yet: it would go with its issue. A reviewed one has done its work.
        var proposals = db.MeetingProposals.AsNoTracking()
            .Where(p => p.IssueId != null && issues.Contains(p.IssueId.Value) && p.Status == ProposalStatus.Pending)
            .Join(keyOf, p => p.IssueId, i => i.Id, (p, i) => new BlockerRow { Kind = "proposal", IssueKey = i.Key, Id = p.Id });
        // Time someone logged in Kupro, or an imported entry someone changed since: working-time records (ADR-021).
        var time = db.TimeEntries.AsNoTracking()
            .Where(e => issues.Contains(e.IssueId) && (!Ours(db, importId, ImportedKinds.Worklog).Contains(e.Id)
                || db.TimeEntryChanges.Any(c => c.EntryId == e.Id && c.Via != Surface.Import)))
            .Join(keyOf, e => e.IssueId, i => i.Id, (e, i) => new BlockerRow { Kind = "time", IssueKey = i.Key, Id = e.Id });
        // An imported entry deleted in Kupro is gone, but its deletion is a record undo must not erase.
        var deletedTime = db.TimeEntryChanges.AsNoTracking()
            .Where(c => Ours(db, importId, ImportedKinds.Worklog).Contains(c.EntryId) && c.Via != Surface.Import && !db.TimeEntries.Any(e => e.Id == c.EntryId))
            .Select(c => new { c.EntryId, c.IssueId }).Distinct()
            .Join(keyOf, c => c.IssueId, i => i.Id, (c, i) => new BlockerRow { Kind = "time", IssueKey = i.Key, Id = c.EntryId });

        var blockers = new List<UndoBlocker>();
        var count = 0;
        foreach (var query in new[] { comments, reviews, files, relations, children, proposals, time, deletedTime })
        {
            count += await query.CountAsync(ct);
            blockers.AddRange((await query.OrderBy(b => b.IssueKey).Take(MaxListed - blockers.Count).ToListAsync(ct)).Select(b => new UndoBlocker(b.Kind, b.IssueKey, b.Id)));
        }

        return new ImportUndoCheck(await edited.CountAsync(ct), editedKeys, count, blockers);
    }

    private static async Task<int> DeleteCreatedAsync(KuproDbContext db, Guid workspaceId, Guid importId, CancellationToken ct)
    {
        var issues = Ours(db, importId, ImportedKinds.Item);

        // Files first: their rows would outlive the issues as orphans. Parents next, so the issues delete in any order.
        await db.Attachments.Where(a => Ours(db, importId, ImportedKinds.Attachment).Contains(a.Id)).ExecuteDeleteAsync(ct);
        await db.Issues.Where(i => issues.Contains(i.Id)).ExecuteUpdateAsync(s => s.SetProperty(i => i.ParentId, (Guid?)null), ct);
        // Imported time entries hold the issue (restrict), so they and their history go before it.
        var entries = Ours(db, importId, ImportedKinds.Worklog);
        await db.TimeEntryChanges.Where(c => entries.Contains(c.EntryId)).ExecuteDeleteAsync(ct);
        await db.TimeEntries.Where(e => entries.Contains(e.Id)).ExecuteDeleteAsync(ct);

        // Comments, the feed, relations, labels on them, aliases, conflicts and ledger rows go with each issue.
        var deleted = await db.Issues.Where(i => issues.Contains(i.Id)).ExecuteDeleteAsync(ct);

        await db.Sprints.Where(s => Ours(db, importId, ImportedKinds.Sprint).Contains(s.Id) && !db.Issues.Any(i => i.SprintId == s.Id)).ExecuteDeleteAsync(ct);
        await db.Milestones.Where(m => Ours(db, importId, ImportedKinds.Version).Contains(m.Id)).ExecuteDeleteAsync(ct);
        await db.Labels.Where(l => Ours(db, importId, ImportedKinds.Label).Contains(l.Id) && !db.IssueLabels.Any(x => x.LabelId == l.Id)).ExecuteDeleteAsync(ct);
        await db.Projects.Where(p => Ours(db, importId, ImportedKinds.Project).Contains(p.Id)
                && !db.Issues.Any(i => i.ProjectId == p.Id) && !db.Sprints.Any(s => s.ProjectId == p.Id)
                && !db.Milestones.Any(m => m.ProjectId == p.Id) && !db.Meetings.Any(m => m.ProjectId == p.Id)
                && !db.FeedbackKeys.Any(k => k.ProjectId == p.Id))
            .ExecuteDeleteAsync(ct);

        // A placeholder someone has since invited is a person now; one still referenced holds someone's history.
        var placeholders = await db.Members.Where(m => Ours(db, importId, ImportedKinds.Person).Contains(m.Id) && m.Status == MemberStatus.Placeholder)
            .Select(m => m.Id).ToListAsync(ct);
        var held = await MemberMerge.ReferencedAsync(db, workspaceId, placeholders, ct);
        var unused = placeholders.Where(id => !held.Contains(id)).ToList();
        await db.Members.Where(m => unused.Contains(m.Id)).ExecuteDeleteAsync(ct);

        await db.ImportedItems.Where(i => i.ImportId == importId).ExecuteDeleteAsync(ct);
        return deleted;
    }

    /// <summary>A blocker as a query can build and sort it.</summary>
    private sealed class BlockerRow
    {
        public required string Kind { get; init; }
        public required string IssueKey { get; init; }
        public Guid Id { get; init; }
    }
}
