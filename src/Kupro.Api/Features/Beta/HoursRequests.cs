using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Kupro.Api.Data;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Users;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Options;

namespace Kupro.Api.Features.Beta;

public enum HoursRequestStatus
{
    /// <summary>Waiting for the operator.</summary>
    Open,

    /// <summary>Extra hours added for the month; asking again reopens it once 80 % of the new total is used.</summary>
    Granted,

    /// <summary>The operator said no for this month, with a reply.</summary>
    Declined,
}

/// <summary>
/// A beta workspace asking Kupro for more AI hours in one month (task 043, ADR-013 "More hours on request"). One per
/// workspace and month: a second person's ask joins it. The usage numbers are a snapshot from the latest ask, so the
/// operator and the pricing report read what the workspace saw. Counts only, never workspace content.
/// </summary>
public sealed class AiHoursRequest : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }

    /// <summary>First day of the month, Copenhagen time, as in <see cref="MeetingUsage.Period"/>.</summary>
    public DateOnly Period { get; set; }

    public HoursRequestStatus Status { get; set; }

    /// <summary>When it was opened, or reopened after a grant: the queue's order.</summary>
    public DateTimeOffset OpenedAt { get; set; }

    // The snapshot, from the latest ask.
    public int Seats { get; set; }
    public decimal HoursIncluded { get; set; }
    public decimal HoursUsed { get; set; }
    public decimal MeetingHours { get; set; }
    public decimal VoiceHours { get; set; }
    public DateTimeOffset? Reached80At { get; set; }
    public DateTimeOffset? RanOutAt { get; set; }
    public int Meetings { get; set; }

    /// <summary>Hours granted this month so far: what <see cref="MeetingBudget"/> adds to the allowance.</summary>
    public int GrantedHours { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    /// <summary>The operator's reply to a decline, or the note with the latest grant.</summary>
    public string? Reply { get; set; }

    public List<AiHoursAsker> Askers { get; set; } = [];
    public List<AiHoursGrant> Grants { get; set; } = [];
}

/// <summary>Someone who asked. An agent's ask is recorded as the person the agent acts for.</summary>
public sealed class AiHoursAsker : ITenantOwned
{
    public Guid RequestId { get; set; }
    public Guid WorkspaceId { get; set; }

    /// <summary>The person's membership, never an agent's.</summary>
    public Guid MemberId { get; set; }
    public DateTimeOffset At { get; set; }
    public bool ViaAgent { get; set; }

    /// <summary>Optional, at most 500 characters; asking again with a note replaces it.</summary>
    public string? Note { get; set; }
}

/// <summary>Hours added to one month's budget. No operator: granted automatically as the workspace's first request.</summary>
public sealed class AiHoursGrant : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid RequestId { get; set; }
    public Guid WorkspaceId { get; set; }
    public int Hours { get; set; }
    public Guid? OperatorId { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset At { get; set; }
}

internal sealed class AiHoursConfiguration :
    IEntityTypeConfiguration<AiHoursRequest>, IEntityTypeConfiguration<AiHoursAsker>, IEntityTypeConfiguration<AiHoursGrant>
{
    public const int NoteLength = 500;

    public void Configure(EntityTypeBuilder<AiHoursRequest> builder)
    {
        builder.ToTable("ai_hours_requests");
        builder.HasIndex(r => new { r.WorkspaceId, r.Period }).IsUnique();
        builder.HasIndex(r => new { r.Status, r.OpenedAt });
        builder.HasOne<Workspace>().WithMany().HasForeignKey(r => r.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.HoursIncluded).HasPrecision(10, 2);
        builder.Property(r => r.HoursUsed).HasPrecision(10, 2);
        builder.Property(r => r.MeetingHours).HasPrecision(10, 2);
        builder.Property(r => r.VoiceHours).HasPrecision(10, 2);
        builder.Property(r => r.Reply).HasMaxLength(NoteLength);
        builder.HasMany(r => r.Askers).WithOne().HasWorkspaceForeignKey(a => a.RequestId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(r => r.Grants).WithOne().HasWorkspaceForeignKey(g => g.RequestId).OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<AiHoursAsker> builder)
    {
        builder.ToTable("ai_hours_askers");
        builder.HasKey(a => new { a.RequestId, a.MemberId });
        builder.HasOne<Member>().WithMany().HasWorkspaceForeignKey(a => a.MemberId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(a => a.Note).HasMaxLength(NoteLength);
    }

    public void Configure(EntityTypeBuilder<AiHoursGrant> builder)
    {
        builder.ToTable("ai_hours_grants");
        builder.HasIndex(g => g.RequestId);
        builder.HasOne<User>().WithMany().HasForeignKey(g => g.OperatorId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(g => g.Note).HasMaxLength(NoteLength);
    }
}

/// <param name="Note">Optional: what the hours are for, or how many more would last the month. Asking again replaces your note.</param>
public sealed record AskForHoursRequest([StringLength(AiHoursConfiguration.NoteLength)] string? Note = null);

/// <param name="Status">open, granted or declined.</param>
/// <param name="AskedAt">The first ask this month, or the latest reopening.</param>
/// <param name="AskedBy">Who asked first.</param>
/// <param name="Askers">Everyone who asked this month.</param>
/// <param name="YouAsked">The caller (or the person their agent acts for) is among them.</param>
/// <param name="HoursGranted">Hours Kupro added this month.</param>
/// <param name="Automatic">The latest grant was the automatic one for a workspace's first request.</param>
/// <param name="Reply">Kupro's reply: the reason for a decline, or a note with the grant.</param>
/// <param name="DecidedAt">When Kupro granted or declined.</param>
public sealed record HoursRequestState(
    HoursRequestStatus Status,
    DateTimeOffset AskedAt,
    string AskedBy,
    int Askers,
    bool YouAsked,
    int HoursGranted,
    bool Automatic,
    string? Reply,
    DateTimeOffset? DecidedAt);

public enum AskForHoursResult
{
    Ok,

    /// <summary>Not in the private beta, or no AI budget on this server.</summary>
    NotAvailable,

    /// <summary>Less than 80 % of the month's hours used.</summary>
    NotLow,

    /// <summary>Kupro declined this month already.</summary>
    Declined,

    /// <summary>An agent whose person is no longer an active Owner or Member.</summary>
    Forbidden,
}

/// <summary>
/// The workspace side of task 043: asking for more AI hours, and the request's state for the usage views. Asking is
/// open to Owners and Members from 80 % of the month's hours; a workspace's first request ever is granted at once with
/// <see cref="BetaOptions.FirstGrantPercent"/> of its seat allowance, later ones wait for the operator.
/// </summary>
public sealed partial class HoursRequestService(
    IDbContextFactory<KuproDbContext> dbFactory,
    WorkspaceContext workspace,
    MeetingBudget budget,
    IOptions<BetaOptions> beta,
    HoursMail mail,
    IEmailSender email,
    TimeProvider clock,
    ILogger<HoursRequestService> logger)
{
    /// <summary>The share of the month's hours from which asking is allowed, as for the 80 % email.</summary>
    public const decimal AskFrom = 0.8m;

    /// <summary>Asking is on: the private beta, with an AI budget configured.</summary>
    public bool Enabled => beta.Value.InviteOnly == true && budget.HasBudget;

    public async Task<(AskForHoursResult Result, HoursRequestState? State)> AskAsync(AskForHoursRequest request, CancellationToken ct)
    {
        if (!Enabled)
        {
            return (AskForHoursResult.NotAvailable, null);
        }

        var workspaceId = workspace.RequireWorkspaceId();
        var now = clock.GetUtcNow();
        var period = MeetingBudget.Period(now);
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        var viaAgent = workspace.AgentName is not null;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var memberId = workspace.MemberId;
        if (viaAgent)
        {
            // An agent asks for the person it acts for: their own membership, not the agent's. The agent's member row
            // keeps the role it was made with, so the person's role now decides (a demoted Owner can't ask as a Guest).
            var person = await db.Members.Where(m => m.UserId == workspace.UserId && m.Kind == MemberKind.Human)
                .Select(m => new { m.Id, m.Role, m.Status }).SingleOrDefaultAsync(ct);
            if (person is null || person.Status != MemberStatus.Active || person.Role < WorkspaceRole.Member)
            {
                return (AskForHoursResult.Forbidden, null);
            }

            memberId = person.Id;
        }

        var (result, notify) = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // One request per workspace and month, and one first request ever: asks from several people serialize here.
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"hours:" + workspaceId}, 0))", ct);
            var usage = await budget.SnapshotAsync(db, ct);
            var existing = await db.AiHoursRequests.Include(r => r.Askers).SingleOrDefaultAsync(r => r.Period == period, ct);
            if (existing?.Status == HoursRequestStatus.Declined)
            {
                return (AskForHoursResult.Declined, (Notify?)null);
            }

            var asked = existing?.Askers.FirstOrDefault(a => a.MemberId == memberId);
            var low = usage.SpentCents >= usage.BudgetCents * AskFrom;
            if (asked is not null && (existing!.Status == HoursRequestStatus.Open || (!low && note is not null)))
            {
                // Asking again only adds or replaces the note. So does a note after a grant (the first request's is at
                // once), while the hours aren't low again: it doesn't reopen the request.
                asked.Note = note ?? asked.Note;
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return (AskForHoursResult.Ok, null);
            }

            if (!low)
            {
                return (AskForHoursResult.NotLow, null);
            }

            var target = existing ?? new AiHoursRequest { Id = Guid.CreateVersion7(), WorkspaceId = workspaceId, Period = period };
            var opening = target.Status != HoursRequestStatus.Open || existing is null;
            if (opening)
            {
                target.Status = HoursRequestStatus.Open;
                target.OpenedAt = now;
                target.DecidedAt = null;
                target.Reply = null;
            }

            target.Seats = usage.Seats;
            target.HoursIncluded = usage.HoursIncluded;
            target.HoursUsed = usage.HoursUsed;
            target.MeetingHours = usage.MeetingHours;
            target.VoiceHours = usage.VoiceHours;
            // The first time this month: a grant clears the meter's warnings, and the report needs when they first ran low.
            target.Reached80At ??= usage.Reached80At;
            target.RanOutAt ??= usage.RanOutAt;
            target.Meetings = await db.Meetings.CountAsync(m => m.StartedAt >= usage.PeriodStart, ct);

            if (asked is null)
            {
                target.Askers.Add(new AiHoursAsker
                {
                    RequestId = target.Id,
                    WorkspaceId = workspaceId,
                    MemberId = memberId,
                    At = now,
                    ViaAgent = viaAgent,
                    Note = note,
                });
            }
            else
            {
                asked.At = now;
                asked.Note = note ?? asked.Note;
            }

            var automatic = 0;
            if (existing is null)
            {
                db.AiHoursRequests.Add(target);
                var first = !await db.AiHoursRequests.AnyAsync(ct);
                if (first && beta.Value.FirstGrantPercent > 0)
                {
                    automatic = (int)Math.Max(1, Math.Ceiling(usage.HoursIncluded * beta.Value.FirstGrantPercent / 100m));
                    Grant(db, target, automatic, null, null, now);
                }
            }

            await db.SaveChangesAsync(ct);
            if (automatic > 0)
            {
                await MeetingBudget.ClearWarningsAsync(db, workspaceId, period, ct);
            }

            await tx.CommitAsync(ct);
            return (AskForHoursResult.Ok, opening ? new Notify(target.Id, automatic, usage.RanOutAt is not null) : null);
        });

        if (result != AskForHoursResult.Ok)
        {
            return (result, null);
        }

        if (notify is { } n)
        {
            // Committed: the emails go out even if the caller has gone.
            await NotifyAsync(n, CancellationToken.None);
        }

        return (AskForHoursResult.Ok, await StateAsync(ct));
    }

    /// <summary>This month's request in the current workspace, if any; null when asking is off.</summary>
    public async Task<HoursRequestState?> StateAsync(CancellationToken ct)
    {
        if (!Enabled)
        {
            return null;
        }

        var period = MeetingBudget.Period(clock.GetUtcNow());
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await StateAsync(db, period, workspace.UserId, ct);
    }

    internal static async Task<HoursRequestState?> StateAsync(KuproDbContext db, DateOnly period, Guid userId, CancellationToken ct)
    {
        var row = await db.AiHoursRequests.AsNoTracking().Where(r => r.Period == period)
            .Select(r => new
            {
                r.Status,
                r.OpenedAt,
                r.GrantedHours,
                r.Reply,
                r.DecidedAt,
                First = r.Askers.OrderBy(a => a.At)
                    .Select(a => db.Members.Where(m => m.Id == a.MemberId).Join(db.Users, m => m.UserId, u => (Guid?)u.Id, (m, u) => u.DisplayName).FirstOrDefault())
                    .FirstOrDefault(),
                Askers = r.Askers.Count,
                You = r.Askers.Any(a => db.Members.Any(m => m.Id == a.MemberId && m.UserId == userId)),
                Automatic = r.Grants.OrderByDescending(g => g.At).Select(g => g.OperatorId == null).FirstOrDefault(),
            })
            .SingleOrDefaultAsync(ct);
        return row is null
            ? null
            : new HoursRequestState(row.Status, row.OpenedAt, row.First ?? "", row.Askers, row.You, row.GrantedHours,
                row.Status == HoursRequestStatus.Granted && row.Automatic, row.Reply, row.DecidedAt);
    }

    /// <summary>Whether the caller can ask now: the beta, an Owner or Member, 80 % used and nothing pending or declined.</summary>
    internal static bool CanAsk(bool beta, WorkspaceRole role, HoursRequestState? state, decimal spentCents, decimal budgetCents) =>
        beta
        && role is WorkspaceRole.Owner or WorkspaceRole.Member
        && spentCents >= budgetCents * AskFrom
        && state?.Status is not (HoursRequestStatus.Declined or HoursRequestStatus.Open);

    /// <summary>Adds hours to the month: the request, its grant row and the budget move together.</summary>
    internal static void Grant(KuproDbContext db, AiHoursRequest request, int hours, Guid? operatorId, string? note, DateTimeOffset now)
    {
        // Added to the context first: its key is set, so found through the navigation alone it would be taken for an update.
        var grant = db.AiHoursGrants.Add(new AiHoursGrant
        {
            Id = Guid.CreateVersion7(),
            RequestId = request.Id,
            WorkspaceId = request.WorkspaceId,
            Hours = hours,
            OperatorId = operatorId,
            Note = note,
            At = now,
        }).Entity;
        request.Grants.Add(grant);
        request.GrantedHours += hours;
        request.Status = HoursRequestStatus.Granted;
        request.DecidedAt = now;
        request.Reply = note;
    }

    private sealed record Notify(Guid RequestId, int AutomaticHours, bool RanOut);

    private async Task NotifyAsync(Notify notify, CancellationToken ct)
    {
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var request = await db.AiHoursRequests.AsNoTracking().Include(r => r.Askers).SingleAsync(r => r.Id == notify.RequestId, ct);
            var name = await db.Workspaces.Where(w => w.Id == request.WorkspaceId).Select(w => w.Name).SingleAsync(ct);
            if (beta.Value.OperatorEmail is { Length: > 0 } to)
            {
                await email.SendAsync(mail.ToOperator(to, name, request, notify.AutomaticHours), ct);
            }
            else
            {
                LogNoOperatorEmail(logger, workspace.Slug);
            }

            if (notify.AutomaticHours > 0)
            {
                await HoursMail.SendDecisionAsync(db, email, mail, request, name, notify.RanOut, logger, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogNotifyFailed(logger, workspace.Slug, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Hours request from {Workspace}: no Beta:OperatorEmail, so no email to the operator")]
    private static partial void LogNoOperatorEmail(ILogger logger, string workspace);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Hours request emails for {Workspace} failed")]
    private static partial void LogNotifyFailed(ILogger logger, string workspace, Exception exception);
}

/// <summary>The hours request emails (task 043): to the operator, and the grant or decline to the people who asked, the
/// Owners and members with billing access, each in their own language (ADR-011).</summary>
public sealed partial class HoursMail(IConfiguration configuration)
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-GB");
    private static readonly CultureInfo Danish = CultureInfo.GetCultureInfo("da-DK");

    private string AppUrl => configuration["Api:PublicUrl"]?.TrimEnd('/') ?? "";

    public EmailMessage ToOperator(string to, string workspaceName, AiHoursRequest r, int automaticHours)
    {
        string H(decimal h) => h.ToString("0.#", English);
        var note = r.Askers.Select(a => a.Note).FirstOrDefault(n => n is not null);
        var subject = automaticHours > 0
            ? $"Hours request from {workspaceName}: granted {automaticHours} h automatically"
            : $"Hours request from {workspaceName}";
        return new EmailMessage(to, subject, $"""
            {workspaceName} has used {H(r.HoursUsed)} of {H(r.HoursIncluded + r.GrantedHours - automaticHours)} AI hours this month ({r.Seats} seats; meetings {H(r.MeetingHours)} h, voice {H(r.VoiceHours)} h, {r.Meetings} meetings).
            {(r.RanOutAt is { } ran ? $"Ran out on {ran.ToString("d MMMM", English)}." : "Not used up yet.")}
            {(note is null ? "No note." : $"Note: \"{note}\"")}
            {(automaticHours > 0 ? $"This was their first request, so Kupro added {automaticHours} hours at once. Nothing to do unless you want to change that." : "Grant or decline it in the queue:")}
            {AppUrl}/operator/hours
            """);
    }

    /// <param name="ranOut">The hours were used up when it was granted, so the microphone was off.</param>
    public EmailMessage Decision(string to, string locale, string workspaceName, AiHoursRequest r, int hours, bool ranOut)
    {
        var danish = locale.StartsWith("da", StringComparison.OrdinalIgnoreCase);
        var culture = danish ? Danish : English;
        var reset = r.Period.AddMonths(1).ToString("d MMMM", culture);
        var reply = string.IsNullOrWhiteSpace(r.Reply) ? "" : $"\n\n\"{r.Reply}\"";
        return (danish, r.Status) switch
        {
            (true, HoursRequestStatus.Granted) => new EmailMessage(to, $"Kupro har givet {workspaceName} {hours} {(hours == 1 ? "AI-time" : "AI-timer")} mere",
                $"I bad om flere AI-timer, og vi har lagt {hours} {(hours == 1 ? "time" : "timer")} oven i denne måned. {(hours == 1 ? "Den" : "De")} gælder til {reset}{(ranOut ? ", og mikrofonen virker igen" : "")}.{reply}\n\nNiels, Kupro"),
            (true, _) => new EmailMessage(to, $"Ingen ekstra AI-timer til {workspaceName} denne måned",
                $"I bad om flere AI-timer. Vi kan ikke give flere denne måned; timerne starter forfra {reset}.{reply}\n\nNiels, Kupro"),
            (false, HoursRequestStatus.Granted) => new EmailMessage(to, $"Kupro added {hours} {(hours == 1 ? "AI hour" : "AI hours")} to {workspaceName}",
                $"You asked for more AI hours, and we've added {hours} {(hours == 1 ? "hour" : "hours")} to this month. {(hours == 1 ? "It lasts" : "They last")} until {reset}{(ranOut ? ", and the microphone works again" : "")}.{reply}\n\nNiels, Kupro"),
            _ => new EmailMessage(to, $"No extra AI hours for {workspaceName} this month",
                $"You asked for more AI hours. We can't add any this month; the hours start again on {reset}.{reply}\n\nNiels, Kupro"),
        };
    }

    /// <summary>The grant or decline, once each to the people who asked, the Owners and members with billing access.</summary>
    internal static async Task SendDecisionAsync(KuproDbContext db, IEmailSender email, HoursMail mail, AiHoursRequest request,
        string workspaceName, bool ranOut, ILogger logger, CancellationToken ct)
    {
        // Called from the operator's cross-tenant service too, so the workspace is filtered here (ADR-009).
        var askers = request.Askers.Select(a => a.MemberId).ToList();
        var ids = await db.Members.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking()
            .Where(m => m.WorkspaceId == request.WorkspaceId && m.Kind == MemberKind.Human && m.UserId != null
                && (askers.Contains(m.Id) || (m.Status == MemberStatus.Active && (m.Role == WorkspaceRole.Owner || m.CanManageBilling))))
            .Select(m => m.UserId!.Value)
            .Distinct()
            .ToListAsync(ct);
        var recipients = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new { u.Email, u.Locale }).ToListAsync(ct);
        var hours = request.Grants.OrderByDescending(g => g.At).Select(g => g.Hours).FirstOrDefault();
        if (hours == 0)
        {
            hours = await db.AiHoursGrants.IgnoreQueryFilters([KuproDbContext.TenantFilter])
                .Where(g => g.RequestId == request.Id).OrderByDescending(g => g.At).Select(g => g.Hours).FirstOrDefaultAsync(ct);
        }

        foreach (var to in recipients)
        {
            try
            {
                await email.SendAsync(mail.Decision(to.Email, to.Locale, workspaceName, request, hours, ranOut), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogSendFailed(logger, request.Id, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Hours request {RequestId}: a decision email failed")]
    private static partial void LogSendFailed(ILogger logger, Guid requestId, Exception exception);
}
