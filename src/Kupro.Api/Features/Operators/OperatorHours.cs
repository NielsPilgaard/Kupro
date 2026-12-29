using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Kupro.Api.Data;
using Kupro.Api.Features.Ai;
using Kupro.Api.Features.Beta;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Outbox;
using Kupro.Api.Features.Realtime;
using Kupro.Api.Features.Workspaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kupro.Api.Features.Operators;

/// <param name="Name">Display name.</param>
/// <param name="At">When they asked (the latest time, if they asked again).</param>
/// <param name="Note">Their note, if any.</param>
/// <param name="ViaAgent">Asked through their agent.</param>
public sealed record OperatorHoursAsker(string Name, DateTimeOffset At, string? Note, bool ViaAgent);

/// <param name="Hours">Hours added.</param>
/// <param name="By">The operator's name; null for the automatic grant on a workspace's first request.</param>
/// <param name="At">When.</param>
/// <param name="Note">The reply sent with it.</param>
public sealed record OperatorHoursGrant(int Hours, string? By, DateTimeOffset At, string? Note);

/// <param name="Period">First day of the month.</param>
/// <param name="HoursUsed">Kupro-paid hours used.</param>
/// <param name="HoursIncluded">Seat allowance plus hours granted that month.</param>
public sealed record OperatorUsageMonthPoint(DateOnly Period, double HoursUsed, double HoursIncluded);

/// <param name="Id">Request id.</param>
/// <param name="WorkspaceName">Display name.</param>
/// <param name="WorkspaceSlug">URL id.</param>
/// <param name="Period">The month asked about.</param>
/// <param name="Status">open, granted or declined.</param>
/// <param name="OpenedAt">Opened, or reopened after a grant: the queue's order.</param>
/// <param name="Askers">Who asked, first first.</param>
/// <param name="Seats">Seats at the latest ask.</param>
/// <param name="HoursIncluded">The seat allowance: seats × hours per seat.</param>
/// <param name="HoursGranted">Hours granted this month so far.</param>
/// <param name="HoursUsed">Kupro-paid hours used at the latest ask.</param>
/// <param name="MeetingHours">Of which the meeting agent.</param>
/// <param name="VoiceHours">Of which voice control.</param>
/// <param name="Reached80At">When 80 % was reached.</param>
/// <param name="RanOutAt">When the hours ran out, if they did.</param>
/// <param name="Meetings">Meetings held this month.</param>
/// <param name="Grants">Grants this month, oldest first.</param>
/// <param name="DecidedAt">The latest grant or decline.</param>
/// <param name="Reply">The decline's reply, or the latest grant's note.</param>
/// <param name="Months">Kupro-paid hours in this month and the two before, oldest first.</param>
public sealed record OperatorHoursRequest(
    Guid Id,
    string WorkspaceName,
    string WorkspaceSlug,
    DateOnly Period,
    HoursRequestStatus Status,
    DateTimeOffset OpenedAt,
    IReadOnlyList<OperatorHoursAsker> Askers,
    int Seats,
    double HoursIncluded,
    int HoursGranted,
    double HoursUsed,
    double MeetingHours,
    double VoiceHours,
    DateTimeOffset? Reached80At,
    DateTimeOffset? RanOutAt,
    int Meetings,
    IReadOnlyList<OperatorHoursGrant> Grants,
    DateTimeOffset? DecidedAt,
    string? Reply,
    IReadOnlyList<OperatorUsageMonthPoint> Months);

/// <param name="Items">Open requests oldest first; decided ones newest first.</param>
/// <param name="Total">Rows matching the filter.</param>
/// <param name="NextCursor">Pass as <c>cursor</c> for the next page; null on the last.</param>
/// <param name="Open">Open requests, whatever the filter.</param>
/// <param name="MedianHoursPerSeat">This month's median Kupro-paid hours per seat across workspaces that used AI.</param>
/// <param name="HoursPerSeat">The seat allowance per seat (2 on hosted).</param>
public sealed record OperatorHoursPage(
    IReadOnlyList<OperatorHoursRequest> Items, int Total, string? NextCursor, int Open, double MedianHoursPerSeat, double HoursPerSeat);

/// <param name="Hours">Whole hours to add to the request's month, 1 to 100.</param>
/// <param name="Note">Optional reply, sent with the email.</param>
/// <param name="GrantsSeen">
/// How many grants the request had when you decided (the length of its <c>grants</c>). A grant on a request that has had
/// another since is refused, so a retry after its people reopened it can't add the hours twice.
/// </param>
public sealed record GrantHoursRequest(
    [Range(1, 100)] int Hours,
    [StringLength(AiHoursConfiguration.NoteLength)] string? Note = null,
    [Range(0, 1000)] int GrantsSeen = 0);

/// <param name="Note">The reply they read in the email and the app. Required.</param>
public sealed record DeclineHoursRequest(
    [Required, StringLength(AiHoursConfiguration.NoteLength, MinimumLength = 1)] string Note);

/// <param name="Name">Display name.</param>
/// <param name="Slug">URL id.</param>
/// <param name="Seats">Seats that month (the latest use), or today's when unknown.</param>
/// <param name="HoursIncluded">Seat allowance.</param>
/// <param name="HoursGranted">Hours granted on request.</param>
/// <param name="HoursUsed">Kupro-paid hours.</param>
/// <param name="MeetingHours">Kupro-paid meeting agent hours.</param>
/// <param name="VoiceHours">Kupro-paid voice control hours.</param>
/// <param name="HoursPerSeat">Kupro-paid hours per seat.</param>
/// <param name="KuproEuro">What Kupro paid.</param>
/// <param name="OwnKeyHours">Hours on the workspace's own AI key, at that route's rates; it costs Kupro nothing.</param>
/// <param name="Reached80At">When 80 % was reached.</param>
/// <param name="RanOutAt">When the hours ran out.</param>
/// <param name="Requests">Hours requests that month (0 or 1).</param>
public sealed record OperatorUsageRow(
    string Name, string Slug, int Seats, double HoursIncluded, int HoursGranted, double HoursUsed, double MeetingHours, double VoiceHours,
    double HoursPerSeat, decimal KuproEuro, double OwnKeyHours, DateTimeOffset? Reached80At, DateTimeOffset? RanOutAt, int Requests);

/// <param name="Workspaces">Workspaces that used AI that month.</param>
/// <param name="OnKuproHours">Of which on Kupro's hours.</param>
/// <param name="MedianHoursPerSeat">Median Kupro-paid hours per seat.</param>
/// <param name="P90HoursPerSeat">90th percentile.</param>
/// <param name="RanOut">Workspaces that used up their hours.</param>
/// <param name="MedianRanOutDay">Median day of the month they ran out; null when none did.</param>
/// <param name="KuproEuro">What Kupro paid in all.</param>
/// <param name="KuproEuroPerSeat">Kupro's AI cost per seat, against the seat price.</param>
/// <param name="Requests">Hours requests.</param>
/// <param name="HoursGranted">Hours granted.</param>
public sealed record OperatorUsageSummary(
    int Workspaces, int OnKuproHours, double MedianHoursPerSeat, double P90HoursPerSeat, int RanOut, int? MedianRanOutDay,
    decimal KuproEuro, decimal KuproEuroPerSeat, int Requests, int HoursGranted);

/// <param name="Period">First day of the month.</param>
/// <param name="Summary">The month's numbers for pricing.</param>
/// <param name="Rows">One per workspace that used AI, most hours per seat first.</param>
public sealed record OperatorUsageMonth(DateOnly Period, OperatorUsageSummary Summary, IReadOnlyList<OperatorUsageRow> Rows);

/// <param name="HoursPerSeat">The seat allowance per seat.</param>
/// <param name="EuroPerHour">The euro value of one hour, which turns spend into hours.</param>
/// <param name="Months">Newest first. Empty when the server has no AI budget.</param>
public sealed record OperatorAiUsage(double HoursPerSeat, decimal EuroPerHour, IReadOnlyList<OperatorUsageMonth> Months);

public enum HoursDecisionResult
{
    Ok,
    NotFound,

    /// <summary>
    /// Granting and declining need an open request. A granted one gets more hours when its people ask again, which
    /// reopens it; so a retried grant can't add the hours twice, and a declined one stays declined for the month.
    /// </summary>
    Decided,

    /// <summary>
    /// The request has had a grant since the operator looked: granted, then reopened when its people asked again. A
    /// retried grant from before would add the hours twice, so the operator looks again.
    /// </summary>
    Changed,
}

/// <summary>
/// The operator's side of task 043: the hours-request queue, grants and declines, and the usage report for pricing.
/// Counts, names and the customer's own note only; no workspace content.
/// </summary>
/// <remarks>
/// Reads and writes span every tenant by design, so tenant-owned tables are queried with
/// <c>IgnoreQueryFilters([TenantFilter])</c> (ADR-009); only <c>/api/v1/operator/*</c>, behind
/// <see cref="OperatorAttribute"/>, and the operator MCP tool call it.
/// </remarks>
public sealed class OperatorHoursService(
    IDbContextFactory<KuproDbContext> dbFactory,
    IOptions<MeetingAgentOptions> options,
    EmailOutbox outbox,
    HoursMail mail,
    RealtimeEvents realtime,
    TimeProvider clock)
{
    private MeetingBudgetOptions? Budget => options.Value.Budget is { EuroPerHour: > 0 } budget ? budget : null;

    public async Task<OperatorHoursPage> ListAsync(HoursRequestStatus? status, int? limit, string? cursor, CancellationToken ct)
    {
        var take = Math.Clamp(limit ?? OperatorService.DefaultLimit, 1, OperatorService.MaxLimit);
        var offset = int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var o) ? o : 0;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var all = db.AiHoursRequests.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking();
        var requests = status is { } s ? all.Where(r => r.Status == s) : all;
        var total = await requests.CountAsync(ct);
        var open = await all.CountAsync(r => r.Status == HoursRequestStatus.Open, ct);
        var ordered = status == HoursRequestStatus.Open
            ? requests.OrderBy(r => r.OpenedAt)
            : requests.OrderBy(r => r.Status == HoursRequestStatus.Open ? 0 : 1).ThenByDescending(r => r.DecidedAt ?? r.OpenedAt);
        var ids = await ordered.ThenBy(r => r.Id).Skip(offset).Take(take).Select(r => r.Id).ToListAsync(ct);
        var items = await ItemsAsync(db, ids, ct);
        var period = MeetingBudget.Period(clock.GetUtcNow());
        var median = Budget is null ? 0 : (await MonthAsync(db, period, ct)).Summary.MedianHoursPerSeat;
        return new OperatorHoursPage(items, total, offset + take < total ? (offset + take).ToString(CultureInfo.InvariantCulture) : null,
            open, median, (double)(Budget?.HoursPerSeat ?? 0));
    }

    /// <summary>Adds hours to an open request's month and emails the people who asked, the Owners and billing.</summary>
    public async Task<(HoursDecisionResult Result, OperatorHoursRequest? Request)> GrantAsync(
        Guid operatorId, Guid id, GrantHoursRequest grant, CancellationToken ct)
    {
        var note = string.IsNullOrWhiteSpace(grant.Note) ? null : grant.Note.Trim();
        return await DecideAsync(operatorId, id, (db, request, now) =>
        {
            if (request.Status != HoursRequestStatus.Open)
            {
                return HoursDecisionResult.Decided;
            }

            if (request.Grants.Count != grant.GrantsSeen)
            {
                return HoursDecisionResult.Changed;
            }

            HoursRequestService.Grant(db, request, grant.Hours, operatorId, note, now);
            db.OperatorActions.Add(Action(operatorId, OperatorActionKind.GrantHours, request, $"{grant.Hours} h" + (note is null ? "" : $": {note}"), now));
            return HoursDecisionResult.Ok;
        }, ct);
    }

    /// <summary>Says no for the month, with the reply they read. Only an open request can be declined.</summary>
    public async Task<(HoursDecisionResult Result, OperatorHoursRequest? Request)> DeclineAsync(
        Guid operatorId, Guid id, DeclineHoursRequest decline, CancellationToken ct)
    {
        var note = decline.Note.Trim();
        return await DecideAsync(operatorId, id, (db, request, now) =>
        {
            if (request.Status != HoursRequestStatus.Open)
            {
                return HoursDecisionResult.Decided;
            }

            request.Status = HoursRequestStatus.Declined;
            request.DecidedAt = now;
            request.Reply = note;
            db.OperatorActions.Add(Action(operatorId, OperatorActionKind.DeclineHours, request, note, now));
            return HoursDecisionResult.Ok;
        }, ct);
    }

    private async Task<(HoursDecisionResult Result, OperatorHoursRequest? Request)> DecideAsync(
        Guid operatorId, Guid id, Func<KuproDbContext, AiHoursRequest, DateTimeOffset, HoursDecisionResult> decide, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var (result, request, emails) = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var workspaceId = await db.AiHoursRequests.IgnoreQueryFilters([KuproDbContext.TenantFilter])
                .Where(r => r.Id == id).Select(r => (Guid?)r.WorkspaceId).SingleOrDefaultAsync(ct);
            if (workspaceId is null)
            {
                return (HoursDecisionResult.NotFound, (AiHoursRequest?)null, (List<OutboxMessage>)[]);
            }

            // The same lock as asking, so a decision and a new ask don't cross.
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"hours:" + workspaceId}, 0))", ct);
            var found = await db.AiHoursRequests.IgnoreQueryFilters([KuproDbContext.TenantFilter])
                .Include(r => r.Askers).Include(r => r.Grants).AsSplitQuery().SingleAsync(r => r.Id == id, ct);
            var decided = decide(db, found, now);
            if (decided != HoursDecisionResult.Ok)
            {
                return (decided, null, []);
            }

            var wasOut = false;
            var granted = found.Status == HoursRequestStatus.Granted;
            if (granted)
            {
                // Read before the grant clears the warnings: the 100 % warning is the meter's "used up". The request keeps
                // the first times, also when the hours ran out after the ask, so the usage report still counts it. The
                // row lock makes a warning being written either land before this read or wait until after the clear.
                await db.Database.ExecuteSqlAsync($"""
                    SELECT 1 FROM meeting_usage
                    WHERE workspace_id = {found.WorkspaceId} AND period = {found.Period} AND paid_by = 'Kupro' AND feature = 'Meetings'
                    FOR UPDATE
                    """, ct);
                var warned = await db.MeetingUsage.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking()
                    .Where(u => u.WorkspaceId == found.WorkspaceId && u.Period == found.Period && u.PaidBy == AiPaidBy.Kupro
                        && u.Feature == AiFeature.Meetings)
                    .Select(u => new { u.Warned80At, u.Warned100At }).SingleOrDefaultAsync(ct);
                wasOut = warned?.Warned100At is not null;
                found.Reached80At ??= warned?.Warned80At;
                found.RanOutAt ??= warned?.Warned100At;
            }

            // The emails are saved with the decision (ADR-025).
            var name = await db.Workspaces.Where(w => w.Id == found.WorkspaceId).Select(w => w.Name).SingleAsync(ct);
            var queued = await HoursMail.AddDecisionEmailsAsync(db, outbox, mail, found, name, wasOut, ct);
            await db.SaveChangesAsync(ct);
            if (granted)
            {
                await MeetingBudget.ClearWarningsAsync(db, found.WorkspaceId, found.Period, ct);
            }

            await tx.CommitAsync(ct);
            return (HoursDecisionResult.Ok, found, queued);
        });
        if (request is null)
        {
            return (result, null);
        }

        // Committed: the push, the emails and the answer don't depend on the caller staying, and a retried grant would add
        // hours twice. The workspace's open meeting panels and AI pages show the decision, and a grant's microphone, at
        // once: before the emails, which are sent one at a time and can wait on a slow mail server.
        await realtime.MeetingUsageChangedAsync(request.WorkspaceId);
        await outbox.SendAsync(emails);
        return (HoursDecisionResult.Ok, (await ItemsAsync(db, [id], CancellationToken.None)).Single());
    }

    private static OperatorAction Action(Guid operatorId, OperatorActionKind kind, AiHoursRequest request, string? note, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(),
        OperatorId = operatorId,
        Kind = kind,
        TargetWorkspaceId = request.WorkspaceId,
        Note = note is { Length: > AiHoursConfiguration.NoteLength } ? note[..AiHoursConfiguration.NoteLength] : note,
        At = now,
    };

    /// <summary>Kupro-paid AI usage per workspace and month, for setting the price and the hours per seat.</summary>
    public async Task<OperatorAiUsage> UsageAsync(int months, CancellationToken ct)
    {
        if (Budget is not { } budget)
        {
            return new OperatorAiUsage(0, 0, []);
        }

        var period = MeetingBudget.Period(clock.GetUtcNow());
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var result = new List<OperatorUsageMonth>();
        for (var i = 0; i < Math.Clamp(months, 1, 12); i++)
        {
            result.Add(await MonthAsync(db, period.AddMonths(-i), ct));
        }

        return new OperatorAiUsage((double)budget.HoursPerSeat, budget.EuroPerHour, result);
    }

    private async Task<OperatorUsageMonth> MonthAsync(KuproDbContext db, DateOnly period, CancellationToken ct)
    {
        var budget = Budget!;
        var centsPerHour = budget.EuroPerHour * 100;
        // Operator reads span tenants (see remarks).
        var usage = await db.MeetingUsage.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking()
            .Where(u => u.Period == period).ToListAsync(ct);
        var ids = usage.Select(u => u.WorkspaceId).Distinct().ToList();
        var members = db.Members.IgnoreQueryFilters([KuproDbContext.TenantFilter]);
        var workspaces = await db.Workspaces.AsNoTracking().Where(w => ids.Contains(w.Id))
            .Select(w => new
            {
                w.Id,
                w.Name,
                w.Slug,
                Seats = members.Where(m => m.WorkspaceId == w.Id).Count(WorkspaceService.IsSeat),
            })
            .ToListAsync(ct);
        var requests = await db.AiHoursRequests.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking()
            .Where(r => r.Period == period).Select(r => new { r.WorkspaceId, r.GrantedHours, r.Reached80At, r.RanOutAt }).ToListAsync(ct);
        var usageOf = usage.ToLookup(u => u.WorkspaceId);
        var requestOf = requests.ToDictionary(r => r.WorkspaceId);

        var rows = workspaces.Select(w =>
        {
            var mine = usageOf[w.Id].ToList();
            var kupro = mine.Where(u => u.PaidBy == AiPaidBy.Kupro).ToList();
            var seats = mine.Max(u => u.Seats) is > 0 and var known ? known : w.Seats;
            var request = requestOf.GetValueOrDefault(w.Id);
            var used = (double)(kupro.Sum(u => u.CostCents) / centsPerHour);
            double Hours(AiFeature f) => (double)(kupro.Where(u => u.Feature == f).Sum(u => u.CostCents) / centsPerHour);
            var meetings = kupro.SingleOrDefault(u => u.Feature == AiFeature.Meetings);
            return new OperatorUsageRow(w.Name, w.Slug, seats, (double)(seats * budget.HoursPerSeat), request?.GrantedHours ?? 0,
                Math.Round(used, 2), Math.Round(Hours(AiFeature.Meetings), 2), Math.Round(Hours(AiFeature.Voice), 2),
                seats > 0 ? Math.Round(used / seats, 2) : 0, Math.Round(kupro.Sum(u => u.CostCents) / 100, 2),
                Math.Round((double)(mine.Where(u => u.PaidBy == AiPaidBy.Workspace).Sum(u => u.CostCents) / centsPerHour), 2),
                // A grant clears the meter's warnings, so the request keeps when they first ran low or out.
                Earliest(request?.Reached80At, meetings?.Warned80At), Earliest(request?.RanOutAt, meetings?.Warned100At),
                request is null ? 0 : 1);
        }).OrderByDescending(r => r.HoursPerSeat).ThenBy(r => r.Name, StringComparer.Ordinal).ToList();

        var onKupro = rows.Where(r => r.HoursUsed > 0).ToList();
        var perSeat = onKupro.Select(r => r.HoursPerSeat).Order().ToList();
        var ranOut = onKupro.Where(r => r.RanOutAt is not null).ToList();
        var days = ranOut.Select(r => TimeZoneInfo.ConvertTime(r.RanOutAt!.Value, Copenhagen).Day).Order().ToList();
        var euro = onKupro.Sum(r => r.KuproEuro);
        var seatsOnKupro = onKupro.Sum(r => r.Seats);
        return new OperatorUsageMonth(period, new OperatorUsageSummary(
            rows.Count, onKupro.Count, Percentile(perSeat, 0.5), Percentile(perSeat, 0.9), ranOut.Count,
            days.Count == 0 ? null : days[(days.Count - 1) / 2], euro, seatsOnKupro > 0 ? Math.Round(euro / seatsOnKupro, 2) : 0,
            requests.Count, requests.Sum(r => r.GrantedHours)), rows);
    }

    private static DateTimeOffset? Earliest(DateTimeOffset? a, DateTimeOffset? b) => a is null ? b : b is null || a < b ? a : b;

    private static readonly TimeZoneInfo Copenhagen = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");

    /// <summary>Nearest-rank percentile of a sorted list; 0 when empty.</summary>
    internal static double Percentile(IReadOnlyList<double> sorted, double p) =>
        sorted.Count == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];

    private async Task<IReadOnlyList<OperatorHoursRequest>> ItemsAsync(KuproDbContext db, List<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var members = db.Members.IgnoreQueryFilters([KuproDbContext.TenantFilter]);
        var rows = await db.AiHoursRequests.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking()
            .Where(r => ids.Contains(r.Id))
            .Select(r => new
            {
                Request = r,
                Workspace = db.Workspaces.Where(w => w.Id == r.WorkspaceId).Select(w => new { w.Name, w.Slug }).First(),
                Askers = r.Askers.OrderBy(a => a.At)
                    .Select(a => new OperatorHoursAsker(
                        members.Where(m => m.Id == a.MemberId).Join(db.Users, m => m.UserId, u => (Guid?)u.Id, (m, u) => u.DisplayName).First(),
                        a.At, a.Note, a.ViaAgent))
                    .ToList(),
                Grants = r.Grants.OrderBy(g => g.At)
                    .Select(g => new OperatorHoursGrant(g.Hours, db.Users.Where(u => u.Id == g.OperatorId).Select(u => u.DisplayName).FirstOrDefault(), g.At, g.Note))
                    .ToList(),
            })
            .AsSplitQuery()
            .ToListAsync(ct);

        // Three months per workspace from the ledger, one query for the page.
        var workspaceIds = rows.Select(r => r.Request.WorkspaceId).Distinct().ToList();
        var oldest = rows.Min(r => r.Request.Period).AddMonths(-2);
        var usage = await db.MeetingUsage.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking()
            .Where(u => workspaceIds.Contains(u.WorkspaceId) && u.Period >= oldest && u.PaidBy == AiPaidBy.Kupro)
            .GroupBy(u => new { u.WorkspaceId, u.Period })
            .Select(g => new { g.Key.WorkspaceId, g.Key.Period, Cents = g.Sum(u => u.CostCents), Seats = g.Max(u => u.Seats) })
            .ToListAsync(ct);
        var grants = await db.AiHoursRequests.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking()
            .Where(r => workspaceIds.Contains(r.WorkspaceId) && r.Period >= oldest)
            .Select(r => new { r.WorkspaceId, r.Period, r.GrantedHours }).ToListAsync(ct);
        var centsPerHour = (Budget?.EuroPerHour ?? 1) * 100;
        var perSeat = Budget?.HoursPerSeat ?? 0;

        var byId = rows.ToDictionary(r => r.Request.Id, r =>
        {
            var q = r.Request;
            var months = Enumerable.Range(0, 3).Select(i => q.Period.AddMonths(i - 2)).Select(p =>
            {
                var u = usage.SingleOrDefault(x => x.WorkspaceId == q.WorkspaceId && x.Period == p);
                var seats = u is { Seats: > 0 } ? u.Seats : q.Seats;
                var granted = grants.Where(x => x.WorkspaceId == q.WorkspaceId && x.Period == p).Sum(x => x.GrantedHours);
                return new OperatorUsageMonthPoint(p, Math.Round((double)((u?.Cents ?? 0) / centsPerHour), 2), (double)(seats * perSeat) + granted);
            }).ToList();
            return new OperatorHoursRequest(q.Id, r.Workspace.Name, r.Workspace.Slug, q.Period, q.Status, q.OpenedAt, r.Askers,
                q.Seats, (double)q.HoursIncluded, q.GrantedHours, (double)q.HoursUsed, (double)q.MeetingHours, (double)q.VoiceHours,
                q.Reached80At, q.RanOutAt, q.Meetings, r.Grants, q.DecidedAt, q.Reply, months);
        });
        return [.. ids.Select(id => byId[id])];
    }
}
