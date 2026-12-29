using System.Diagnostics.Metrics;
using System.Globalization;
using Kupro.Api.Data;
using Kupro.Api.Features.Ai;
using Kupro.Api.Features.Beta;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Outbox;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Options;

namespace Kupro.Api.Features.Meetings;

/// <summary>
/// One workspace's AI usage in one month, by who paid and which feature (ADR-013 "Meeting agent usage", ADR-022 decision 5).
/// Only Kupro's rows count against the budget, meetings and voice control together. Last months' rows stay for reporting.
/// </summary>
public sealed class MeetingUsage : ITenantOwned
{
    public Guid WorkspaceId { get; set; }

    /// <summary>First day of the month, Copenhagen time.</summary>
    public DateOnly Period { get; set; }

    /// <summary>Kupro's key within the budget, or the workspace's own connection.</summary>
    public AiPaidBy PaidBy { get; set; }

    /// <summary>The meeting agent or voice control (task 036), so usage can show them apart.</summary>
    public AiFeature Feature { get; set; }

    public double AudioSeconds { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }

    /// <summary>What speech and tokens cost at the routes' rates.</summary>
    public decimal CostCents { get; set; }

    /// <summary>Seats at the latest use this month, for the operator's usage report (task 043); 0 on older rows.</summary>
    public int Seats { get; set; }

    /// <summary>Kept on the <see cref="AiFeature.Meetings"/> row only: the warnings are about the whole budget.</summary>
    public DateTimeOffset? Warned80At { get; set; }

    public DateTimeOffset? Warned100At { get; set; }
}

/// <summary>What spent the AI usage: the ledger's feature dimension (ADR-022 decision 5).</summary>
public enum AiFeature
{
    /// <summary>The meeting agent (task 015).</summary>
    Meetings,

    /// <summary>Push-to-talk commands and dictation (task 036).</summary>
    Voice,
}

/// <summary>Server-wide spend per day, for the daily ceiling. Not tenant-owned: it sums every workspace.</summary>
public sealed class MeetingAgentSpend
{
    /// <summary>Copenhagen date.</summary>
    public DateOnly Day { get; set; }

    public decimal CostCents { get; set; }
}

internal sealed class MeetingUsageConfiguration : IEntityTypeConfiguration<MeetingUsage>, IEntityTypeConfiguration<MeetingAgentSpend>
{
    public void Configure(EntityTypeBuilder<MeetingUsage> builder)
    {
        builder.ToTable("meeting_usage");
        builder.HasKey(u => new { u.WorkspaceId, u.Period, u.PaidBy, u.Feature });
        builder.Property(u => u.PaidBy).HasConversion<string>().HasMaxLength(16);
        builder.Property(u => u.Feature).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<Workspace>().WithMany().HasForeignKey(u => u.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(u => u.CostCents).HasPrecision(14, 4);
    }

    public void Configure(EntityTypeBuilder<MeetingAgentSpend> builder)
    {
        builder.ToTable("meeting_agent_spend");
        builder.HasKey(s => s.Day);
        builder.Property(s => s.CostCents).HasPrecision(14, 4);
    }
}

public enum BudgetState
{
    Available,

    /// <summary>The workspace used its hours this month.</summary>
    Spent,

    /// <summary>The server-wide daily ceiling is reached: a workspace with hours left falls back until tomorrow.</summary>
    Ceiling,
}

/// <param name="HoursUsed">Meeting hours used this month: what was spent, in hours at the configured hour value.</param>
/// <param name="HoursIncluded">Hours per seat times seats, pooled.</param>
/// <param name="ResetsOn">The first of next month, when the hours reset.</param>
/// <param name="Spent">True when the hours are used up or the server-wide daily ceiling is reached: the microphone is
/// off and typed text gets keyword proposals.</param>
/// <param name="HoursGranted">Extra hours Kupro added this month on request (task 043), on top of <paramref name="HoursIncluded"/>.</param>
/// <param name="Request">This month's request for more hours, in the private beta; null when there is none.</param>
/// <param name="DailyLimit">With <paramref name="Spent"/>: the server-wide daily ceiling is the reason, so it works again
/// tomorrow; the workspace still has hours.</param>
/// <param name="CanRequest">The caller may ask Kupro for more hours now: private beta, Owner or Member, 80 % used, nothing pending.</param>
public sealed record MeetingUsageResponse(
    double HoursUsed, double HoursIncluded, DateOnly ResetsOn, bool Spent, double HoursGranted = 0, HoursRequestState? Request = null,
    bool CanRequest = false, bool DailyLimit = false);

/// <summary>The month's numbers an hours request stores (task 043).</summary>
public sealed record UsageSnapshot(
    decimal SpentCents, decimal BudgetCents, int Seats, decimal HoursIncluded, decimal HoursUsed, decimal MeetingHours, decimal VoiceHours,
    DateTimeOffset? Reached80At, DateTimeOffset? RanOutAt, DateTimeOffset PeriodStart);

/// <summary>
/// The meeting agent's AI budget (task 017, ADR-013): meters speech seconds and tokens per workspace per month, says
/// when a call may spend, and warns billing at 80 % and 100 %. Without <see cref="MeetingAgentOptions.Budget"/> it still
/// meters but never limits (self-hosted).
/// </summary>
public sealed partial class MeetingBudget(
    IDbContextFactory<KuproDbContext> dbFactory,
    WorkspaceContext workspace,
    IOptions<MeetingAgentOptions> options,
    IOptions<BetaOptions> beta,
    EmailOutbox outbox,
    MeetingAgentMetrics metrics,
    TimeProvider clock,
    ILogger<MeetingBudget> logger)
{
    private const decimal WarnAt = 0.8m;

    private static readonly TimeZoneInfo Copenhagen = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");

    private MeetingBudgetOptions? Budget => options.Value.Budget is { EuroPerHour: > 0 } budget ? budget : null;

    /// <summary>A budget is configured (hosted Kupro); without one nothing is limited and nobody needs to ask for hours.</summary>
    public bool HasBudget => Budget is not null;

    /// <summary>Before a model call: whether it may spend. A refusal is counted for the ceiling alert.</summary>
    public async Task<BudgetState> CheckAsync(CancellationToken ct)
    {
        if (Budget is null)
        {
            return BudgetState.Available;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var state = (await ReadAsync(db, ct)).State;
        if (state != BudgetState.Available)
        {
            metrics.Refused(state);
        }

        return state;
    }

    /// <summary>This month's usage, for settings and the meeting panel; null when there is no budget.</summary>
    public async Task<MeetingUsageResponse?> UsageAsync(CancellationToken ct)
    {
        if (Budget is not { } budget)
        {
            return null;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var (state, spentCents, budgetCents) = await ReadAsync(db, ct);
        var centsPerHour = budget.EuroPerHour * 100;
        var period = Period(clock.GetUtcNow());
        var granted = await GrantedHoursAsync(db, period, ct);
        var inBeta = beta.Value.InviteOnly == true;
        var request = inBeta ? await HoursRequestService.StateAsync(db, period, workspace.UserId, ct) : null;
        return new MeetingUsageResponse(
            (double)Math.Round(spentCents / centsPerHour, 2), (double)Math.Round(budgetCents / centsPerHour - granted, 2),
            period.AddMonths(1), state != BudgetState.Available, granted, request,
            HoursRequestService.CanAsk(inBeta, workspace.Role, request, spentCents, budgetCents), state == BudgetState.Ceiling);
    }

    /// <summary>The month's numbers for an hours request, read inside the asking transaction (task 043).</summary>
    public async Task<UsageSnapshot> SnapshotAsync(KuproDbContext db, CancellationToken ct)
    {
        var budget = Budget!;
        var period = Period(clock.GetUtcNow());
        var rows = await db.MeetingUsage.AsNoTracking().Where(u => u.Period == period && u.PaidBy == AiPaidBy.Kupro).ToListAsync(ct);
        var seats = await db.Members.CountAsync(WorkspaceService.IsSeat, ct);
        var budgetCents = await BudgetCentsAsync(db, ct);
        var centsPerHour = budget.EuroPerHour * 100;
        var spent = rows.Sum(u => u.CostCents);
        decimal Hours(AiFeature feature) => Math.Round(rows.Where(u => u.Feature == feature).Sum(u => u.CostCents) / centsPerHour, 2);
        var meetings = rows.SingleOrDefault(u => u.Feature == AiFeature.Meetings);
        return new UsageSnapshot(
            spent, budgetCents, seats, seats * budget.HoursPerSeat, Math.Round(spent / centsPerHour, 2),
            Hours(AiFeature.Meetings), Hours(AiFeature.Voice), meetings?.Warned80At, meetings?.Warned100At, PeriodStart(period));
    }

    /// <summary>The first instant of a month, Copenhagen time.</summary>
    internal static DateTimeOffset PeriodStart(DateOnly period)
    {
        var local = period.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, Copenhagen.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>
    /// After a grant: the month's warnings start over, so the 80 % and 100 % emails count against the new total.
    /// Raw SQL skips the tenant filter, so the workspace id is passed explicitly.
    /// </summary>
    internal static Task<int> ClearWarningsAsync(KuproDbContext db, Guid workspaceId, DateOnly period, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            UPDATE meeting_usage SET warned80at = NULL, warned100at = NULL
            WHERE workspace_id = {workspaceId} AND period = {period} AND paid_by = 'Kupro' AND feature = 'Meetings'
            """, ct);

    /// <summary>
    /// Makes the row the month's warnings are kept on, if only voice has spent so far. Raw SQL skips the tenant filter,
    /// so the workspace id is passed explicitly.
    /// </summary>
    internal static Task<int> EnsureWarningsRowAsync(KuproDbContext db, Guid workspaceId, DateOnly period, int seats, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO meeting_usage (workspace_id, period, paid_by, feature, audio_seconds, input_tokens, output_tokens, cost_cents, seats)
            VALUES ({workspaceId}, {period}, 'Kupro', 'Meetings', 0, 0, 0, 0, {seats})
            ON CONFLICT (workspace_id, period, paid_by, feature) DO NOTHING
            """, ct);

    private static Task<int> GrantedHoursAsync(KuproDbContext db, DateOnly period, CancellationToken ct) =>
        db.AiHoursRequests.Where(r => r.Period == period).SumAsync(r => r.GrantedHours, ct);

    /// <summary>One utterance's audio, at the rate of the route that transcribed it.</summary>
    public Task RecordAudioAsync(double seconds, ResolvedAiRoute resolved, AiFeature feature, CancellationToken ct)
    {
        var route = resolved.Route;
        var cents = (decimal)seconds / 60 * (route.EuroPerAudioMinute ?? 0) * 100;
        metrics.Audio(seconds, route.Model);
        return RecordAsync(seconds, 0, 0, cents, "transcription", route.Model, resolved.PaidBy, feature, ct);
    }

    /// <summary>One chat call's tokens (meeting extraction, a voice command, a tidy-up), at the rates of the route that made it.</summary>
    public Task RecordTokensAsync(ModelUsage usage, ResolvedAiRoute resolved, AiFeature feature, CancellationToken ct)
    {
        var route = resolved.Route;
        var input = route.EuroPerMillionInputTokens ?? 0;
        var cents = ((usage.InputTokens - usage.CachedInputTokens) * input
            + usage.CachedInputTokens * (route.EuroPerMillionCachedInputTokens ?? input)
            + usage.OutputTokens * (route.EuroPerMillionOutputTokens ?? 0)) / 1_000_000m * 100;
        metrics.Tokens(usage, route.Model);
        var seam = feature == AiFeature.Voice ? "voice" : "extraction";
        return RecordAsync(0, usage.InputTokens, usage.OutputTokens, cents, seam, route.Model, resolved.PaidBy, feature, ct);
    }

    /// <summary>This month's usage by who paid, meetings and voice together, for the AI settings (ADR-022 decision 5).</summary>
    public async Task<(DateOnly Period, IReadOnlyList<AiUsageResponse> Usage)> UsageByPayerAsync(CancellationToken ct)
    {
        var period = Period(clock.GetUtcNow());
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.MeetingUsage.AsNoTracking().Where(u => u.Period == period)
            .GroupBy(u => u.PaidBy)
            .Select(g => new
            {
                PaidBy = g.Key,
                Audio = g.Sum(u => u.AudioSeconds),
                Input = g.Sum(u => u.InputTokens),
                Output = g.Sum(u => u.OutputTokens),
                Cents = g.Sum(u => u.CostCents),
            })
            .ToListAsync(ct);
        return (period, rows.OrderBy(u => u.PaidBy).Select(u => new AiUsageResponse(
            u.PaidBy, Math.Round(u.Audio / 60, 1), u.Input, u.Output, Math.Round(u.Cents / 100, 2))).ToList());
    }

    private async Task RecordAsync(double seconds, long input, long output, decimal cents, string seam, string? model, AiPaidBy paidBy,
        AiFeature feature, CancellationToken ct)
    {
        var workspaceId = workspace.RequireWorkspaceId();
        var now = clock.GetUtcNow();
        var period = Period(now);
        var kupro = paidBy == AiPaidBy.Kupro;
        if (kupro)
        {
            // Kupro's spend only: the dashboard and the daily ceiling are about what Kupro pays.
            metrics.Spend(cents, seam, model, workspace.Slug);
        }

        var payer = paidBy.ToString();
        var by = feature.ToString();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var seats = await db.Members.CountAsync(WorkspaceService.IsSeat, ct);

        // One atomic increment per row, so utterances from several microphones at once are all counted. Raw SQL skips
        // the tenant filter, so the workspace id is passed explicitly.
        var total = (await db.Database.SqlQuery<decimal>($"""
            INSERT INTO meeting_usage AS u (workspace_id, period, paid_by, feature, audio_seconds, input_tokens, output_tokens, cost_cents, seats)
            VALUES ({workspaceId}, {period}, {payer}, {by}, {seconds}, {input}, {output}, {cents}, {seats})
            ON CONFLICT (workspace_id, period, paid_by, feature) DO UPDATE SET
                audio_seconds = u.audio_seconds + excluded.audio_seconds,
                input_tokens = u.input_tokens + excluded.input_tokens,
                output_tokens = u.output_tokens + excluded.output_tokens,
                cost_cents = u.cost_cents + excluded.cost_cents,
                seats = excluded.seats
            RETURNING u.cost_cents AS "Value"
            """).ToListAsync(ct))[0];
        if (kupro && Budget is not null && feature != AiFeature.Meetings)
        {
            // One budget for meetings and voice: warn on what both spent. The warnings are claimed on the meetings row,
            // so it must exist.
            await EnsureWarningsRowAsync(db, workspaceId, period, seats, ct);
        }

        if (kupro && Budget is not null)
        {
            total = await db.MeetingUsage.Where(u => u.Period == period && u.PaidBy == AiPaidBy.Kupro).SumAsync(u => u.CostCents, ct);
        }

        if (kupro && cents > 0)
        {
            var today = Today(now);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO meeting_agent_spend AS s (day, cost_cents) VALUES ({today}, {cents})
                ON CONFLICT (day) DO UPDATE SET cost_cents = s.cost_cents + excluded.cost_cents
                """, ct);
        }

        if (kupro && Budget is not null)
        {
            await WarnAsync(db, workspaceId, period, total, now, ct);
        }
    }

    /// <summary>
    /// Emails everyone with billing access once at 80 % and once at 100 % a month. Each threshold is claimed with a
    /// conditional update, so concurrent calls crossing it send one email. Crossing both at once sends only the 100 %.
    /// The claim and its emails commit together (ADR-025).
    /// </summary>
    private async Task WarnAsync(KuproDbContext db, Guid workspaceId, DateOnly period, decimal totalCents, DateTimeOffset now,
        CancellationToken ct)
    {
        var budgetCents = await BudgetCentsAsync(db, ct);
        if (budgetCents <= 0 || totalCents < budgetCents * WarnAt)
        {
            return;
        }

        List<OutboxMessage> emails;
        try
        {
            emails = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var queued = await AddWarningsAsync(db, workspaceId, period, totalCents, budgetCents, now, ct);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return queued;
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The usage is already recorded: a failed warning mustn't fail the call that spent it. The claim rolled
            // back with its emails, so the next recorded usage tries again.
            LogWarningFailed(logger, workspaceId, ex);
            return;
        }

        await outbox.SendAsync(emails);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Couldn't stage the AI budget warning for workspace {WorkspaceId}")]
    private static partial void LogWarningFailed(ILogger logger, Guid workspaceId, Exception exception);

    private async Task<List<OutboxMessage>> AddWarningsAsync(KuproDbContext db, Guid workspaceId, DateOnly period, decimal totalCents,
        decimal budgetCents, DateTimeOffset now, CancellationToken ct)
    {
        var full = totalCents >= budgetCents && await db.Database.ExecuteSqlAsync($"""
            UPDATE meeting_usage SET warned100at = {now}, warned80at = COALESCE(warned80at, {now})
            WHERE workspace_id = {workspaceId} AND period = {period} AND paid_by = 'Kupro' AND feature = 'Meetings' AND warned100at IS NULL
            """, ct) == 1;
        var almost = !full && await db.Database.ExecuteSqlAsync($"""
            UPDATE meeting_usage SET warned80at = {now}
            WHERE workspace_id = {workspaceId} AND period = {period} AND paid_by = 'Kupro' AND feature = 'Meetings' AND warned80at IS NULL
            """, ct) == 1;
        if (!full && !almost)
        {
            return [];
        }

        var name = await db.Workspaces.Where(w => w.Id == workspaceId).Select(w => w.Name).SingleAsync(ct);
        var recipients = await db.Members.AsNoTracking()
            .Where(m => m.Kind == MemberKind.Human && m.Status == MemberStatus.Active
                && (m.Role == WorkspaceRole.Owner || m.CanManageBilling))
            .Select(m => db.Users.Where(u => u.Id == m.UserId).Select(u => new { u.Email, u.Locale }).FirstOrDefault())
            .ToListAsync(ct);
        var hours = (double)(budgetCents / (Budget!.EuroPerHour * 100));
        var reset = period.AddMonths(1);
        return [.. recipients.Where(r => r is not null)
            .Select(to => outbox.Add(db, Message(to!.Email, to.Locale, name, full, hours, reset), EmailKinds.AiBudgetWarning))];
    }

    private static EmailMessage Message(string to, string locale, string workspaceName, bool full, double hours, DateOnly reset)
    {
        var danish = locale.StartsWith("da", StringComparison.OrdinalIgnoreCase);
        var culture = CultureInfo.GetCultureInfo(danish ? "da-DK" : "en-GB");
        var included = hours.ToString("0.#", culture);
        var on = reset.ToString("d MMMM", culture);
        return (danish, full) switch
        {
            (true, true) => new EmailMessage(to, $"Mødetimerne i {workspaceName} er brugt op",
                $"Alle {included} mødetimer er brugt denne måned. Mikrofonen er slået fra indtil {on}. Tekst, der sendes via API, CLI eller MCP, bliver stadig til forslag, men med en enklere søgning på nøgleord."),
            (true, false) => new EmailMessage(to, $"80 % af mødetimerne i {workspaceName} er brugt",
                $"I har brugt 80 % af de {included} mødetimer i denne måned. Når de er brugt op, er mikrofonen slået fra indtil {on}."),
            (false, true) => new EmailMessage(to, $"The meeting hours in {workspaceName} are used up",
                $"All {included} meeting hours are used this month. The microphone is off until {on}. Text sent through the API, CLI or MCP still turns into proposals with a simpler keyword matcher."),
            (false, false) => new EmailMessage(to, $"80% of the meeting hours in {workspaceName} are used",
                $"80% of this month's {included} meeting hours are used. When they run out, the microphone stops until {on}."),
        };
    }

    private async Task<(BudgetState State, decimal SpentCents, decimal BudgetCents)> ReadAsync(KuproDbContext db, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var period = Period(now);
        // One row per feature (meetings, voice); Kupro's budget is their sum.
        var spent = await db.MeetingUsage.Where(u => u.Period == period && u.PaidBy == AiPaidBy.Kupro)
            .SumAsync(u => u.CostCents, ct);
        var budgetCents = await BudgetCentsAsync(db, ct);
        if (spent >= budgetCents)
        {
            // Before the ceiling: a workspace out of hours isn't helped by tomorrow.
            return (BudgetState.Spent, spent, budgetCents);
        }

        if (Budget!.DailyCeilingEuro is { } ceiling)
        {
            var today = Today(now);
            var day = await db.MeetingAgentSpend.Where(s => s.Day == today).Select(s => s.CostCents).SingleOrDefaultAsync(ct);
            if (day >= ceiling * 100)
            {
                return (BudgetState.Ceiling, spent, budgetCents);
            }
        }

        return (BudgetState.Available, spent, budgetCents);
    }

    /// <summary>
    /// Hours per seat times seats, plus the hours Kupro granted this month on request (task 043), in cents. Until billing
    /// exists every workspace counts as paid with its current seats (task 017); the trial's own allowance comes with billing.
    /// </summary>
    private async Task<decimal> BudgetCentsAsync(KuproDbContext db, CancellationToken ct)
    {
        var seats = await db.Members.CountAsync(WorkspaceService.IsSeat, ct);
        var granted = await GrantedHoursAsync(db, Period(clock.GetUtcNow()), ct);
        return (seats * Budget!.HoursPerSeat + granted) * Budget.EuroPerHour * 100;
    }

    private static DateOnly Today(DateTimeOffset now) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Copenhagen).DateTime);

    internal static DateOnly Period(DateTimeOffset now)
    {
        var today = Today(now);
        return new DateOnly(today.Year, today.Month, 1);
    }
}

/// <summary>
/// Meeting agent spend for Grafana (ADR-014): audio, tokens and euro by model, euro by workspace for the top-spenders
/// panel, and refusals, which the daily-ceiling alert watches.
/// </summary>
public sealed class MeetingAgentMetrics
{
    private readonly Counter<double> _audio;
    private readonly Counter<long> _tokens;
    private readonly Counter<double> _spend;
    private readonly Counter<long> _refused;

    public MeetingAgentMetrics(IMeterFactory meters, IHostEnvironment environment)
    {
        // The API's own meter, which ServiceDefaults exports.
        var meter = meters.Create(environment.ApplicationName);
        _audio = meter.CreateCounter<double>("kupro.meeting_agent.audio", "s", "Audio sent to speech-to-text");
        _tokens = meter.CreateCounter<long>("kupro.meeting_agent.tokens", "{token}", "Tokens used by proposal extraction");
        _spend = meter.CreateCounter<double>("kupro.meeting_agent.spend", "{euro}", "What speech and tokens cost at the configured rates");
        _refused = meter.CreateCounter<long>("kupro.meeting_agent.refused", "{call}", "Model calls refused: budget used up or daily ceiling reached");
    }

    public void Audio(double seconds, string? model) => _audio.Add(seconds, new KeyValuePair<string, object?>("model", model));

    public void Tokens(ModelUsage usage, string? model)
    {
        _tokens.Add(usage.InputTokens, new("model", model), new("direction", "input"));
        _tokens.Add(usage.OutputTokens, new("model", model), new("direction", "output"));
    }

    public void Spend(decimal cents, string seam, string? model, string workspace) =>
        _spend.Add((double)(cents / 100), new("seam", seam), new("model", model), new("workspace", workspace));

    public void Refused(BudgetState state) =>
        _refused.Add(1, new KeyValuePair<string, object?>("reason", state == BudgetState.Ceiling ? "ceiling" : "budget"));
}
