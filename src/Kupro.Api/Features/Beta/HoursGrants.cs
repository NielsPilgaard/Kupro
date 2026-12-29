using Kupro.Api.Data;
using Kupro.Api.Features.Ai;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Outbox;
using Kupro.Api.Features.Realtime;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Beta;

/// <param name="Request">The request, tracked, with its askers.</param>
/// <param name="Hours">Whole hours to add to its month.</param>
/// <param name="OperatorId">Who grants; null for the automatic grant on a workspace's first request.</param>
/// <param name="Note">The reply sent with it.</param>
public sealed record HoursToGrant(AiHoursRequest Request, int Hours, Guid? OperatorId = null, string? Note = null);

/// <param name="Result">The caller's answer.</param>
/// <param name="Grant">Hours to add, if any.</param>
/// <param name="Emails">Queues the caller's own emails. Runs after the grant, so they can tell what it did.</param>
public sealed record HoursStep<T>(T Result, HoursToGrant? Grant = null, Func<Task<List<OutboxMessage>>>? Emails = null);

/// <summary>
/// The one way to add AI hours to a month (task 088), for the automatic first grant and the operator's: every grant
/// keeps the month's warning times, starts the warnings over, and tells the workspace's open pages and its people.
/// </summary>
public sealed class HoursGrants(
    IDbContextFactory<KuproDbContext> dbFactory,
    EmailOutbox outbox,
    HoursMail mail,
    RealtimeEvents realtime,
    TimeProvider clock)
{
    /// <summary>Asks, grants and declines in one workspace wait for each other until the transaction ends.</summary>
    internal static Task LockAsync(KuproDbContext db, Guid workspaceId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"hours:" + workspaceId}, 0))", ct);

    /// <summary>
    /// Runs <paramref name="decide"/> under the workspace's lock, makes the grant it returns, and saves everything it
    /// changed. It runs again when the transaction is retried.
    /// </summary>
    public async Task<T> RunAsync<T>(Guid workspaceId, Func<KuproDbContext, Task<HoursStep<T>>> decide, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var (step, emails) = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await LockAsync(db, workspaceId, ct);
            var decided = await decide(db);
            var wasOut = decided.Grant is { } grant && await GrantAsync(db, grant, ct);

            // The emails are saved with the decision (ADR-025).
            var queued = decided.Emails is { } own ? await own() : [];
            if (decided.Grant is { Request: var granted })
            {
                queued.AddRange(await HoursMail.AddDecisionEmailsAsync(db, outbox, mail, granted, wasOut, ct));
            }

            await db.SaveChangesAsync(ct);
            if (decided.Grant is not null)
            {
                await MeetingBudget.ClearWarningsAsync(db, workspaceId, decided.Grant.Request.Period, ct);
            }

            await tx.CommitAsync(ct);
            return (decided, queued);
        });

        // Committed: the push and the emails don't depend on the caller staying. The push goes first, because the emails
        // are sent one at a time and can wait on a slow mail server: open meeting panels get the microphone back at once.
        if (step.Grant is not null)
        {
            await realtime.MeetingUsageChangedAsync(workspaceId);
        }

        await outbox.SendAsync(emails);
        return step.Result;
    }

    /// <summary>The request, its grant row and the budget move together. True when the month's hours were used up.</summary>
    private async Task<bool> GrantAsync(KuproDbContext db, HoursToGrant grant, CancellationToken ct)
    {
        var request = grant.Request;
        // Read before the warnings are cleared: the 100 % warning is the meter's "used up". The request keeps the first
        // times, also when the hours ran out after the ask, so the usage report still counts it. The row lock makes a
        // warning being written either land before this read or wait until after the clear, so the row must exist first.
        await MeetingBudget.EnsureWarningsRowAsync(db, request.WorkspaceId, request.Period, request.Seats, ct);
        await db.Database.ExecuteSqlAsync($"""
            SELECT 1 FROM meeting_usage
            WHERE workspace_id = {request.WorkspaceId} AND period = {request.Period} AND paid_by = 'Kupro' AND feature = 'Meetings'
            FOR UPDATE
            """, ct);
        // The operator grants from outside the workspace, so it is filtered here (ADR-009).
        var warned = await db.MeetingUsage.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking()
            .Where(u => u.WorkspaceId == request.WorkspaceId && u.Period == request.Period && u.PaidBy == AiPaidBy.Kupro
                && u.Feature == AiFeature.Meetings)
            .Select(u => new { u.Warned80At, u.Warned100At }).SingleOrDefaultAsync(ct);
        request.Reached80At ??= warned?.Warned80At;
        request.RanOutAt ??= warned?.Warned100At;

        var now = clock.GetUtcNow();
        // Added to the context first: its key is set, so found through the navigation alone it would be taken for an update.
        request.Grants.Add(db.AiHoursGrants.Add(new AiHoursGrant
        {
            Id = Guid.CreateVersion7(),
            RequestId = request.Id,
            WorkspaceId = request.WorkspaceId,
            Hours = grant.Hours,
            OperatorId = grant.OperatorId,
            Note = grant.Note,
            At = now,
        }).Entity);
        request.GrantedHours += grant.Hours;
        request.Status = HoursRequestStatus.Granted;
        request.DecidedAt = now;
        request.Reply = grant.Note;
        return warned?.Warned100At is not null;
    }
}
