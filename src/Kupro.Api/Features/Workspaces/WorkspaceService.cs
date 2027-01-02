using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using Kupro.Api.Data;
using Kupro.Api.Features.Attachments;
using Kupro.Api.Features.Beta;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Imports;
using Kupro.Api.Features.Outbox;
using Kupro.Api.Features.Realtime;
using Kupro.Api.Features.Voice.Reports;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Kupro.Api.Features.Workspaces;

/// <param name="Name">Display name, e.g. "Acme".</param>
/// <param name="Slug">URL id: lowercase letters, digits and dashes, e.g. <c>acme</c>. Immutable.</param>
public sealed record CreateWorkspaceRequest(
    [Required, StringLength(100, MinimumLength = 1)] string Name,
    [Required, StringLength(40, MinimumLength = 2), RegularExpression("^[a-z0-9][a-z0-9-]*[a-z0-9]$")] string Slug);

/// <param name="Name">New display name.</param>
/// <param name="HoursPerWeek">Capacity per person per week used by the delivery plan.</param>
/// <param name="TimeRegistration">Turn time registration on or off (ADR-021). Off keeps existing entries.</param>
/// <param name="VoiceReports">
/// Whether members are offered to send Kupro a voice command that went wrong, one recording at a time. <c>off</c> hides
/// the offer; reports already sent stay the person's own to delete.
/// </param>
public sealed record UpdateWorkspaceRequest(
    [StringLength(100, MinimumLength = 1)] string? Name = null,
    [Range(1, 80)] decimal? HoursPerWeek = null,
    bool? TimeRegistration = null,
    VoiceReportSetting? VoiceReports = null);

/// <param name="Id">Workspace id.</param>
/// <param name="Slug">URL id used in every workspace route.</param>
/// <param name="Name">Display name.</param>
/// <param name="Role">Your role in this workspace.</param>
public sealed record WorkspaceSummary(Guid Id, string Slug, string Name, WorkspaceRole Role);

/// <param name="Id">Workspace id.</param>
/// <param name="Slug">URL id.</param>
/// <param name="Name">Display name.</param>
/// <param name="HoursPerWeek">Capacity per person per week.</param>
/// <param name="Role">Your role.</param>
/// <param name="Seats">Active human owners and members (ADR-013).</param>
/// <param name="Guests">Active guests and pending guest invites.</param>
/// <param name="GuestLimit">Most guests the seats allow (5 per seat on hosted Kupro); null when uncapped.</param>
/// <param name="CanManageBilling">Whether you have billing access: Owners, and members an Owner granted it.</param>
/// <param name="TimeRegistration">Whether members log time on issues (ADR-021).</param>
/// <param name="Agents">Active agent members.</param>
/// <param name="AgentLimit">Most agents the seats allow (1 per seat on hosted Kupro); null when uncapped.</param>
/// <param name="VoiceReports">Whether members are offered to send Kupro a failed voice command; null when this server takes none.</param>
public sealed record WorkspaceResponse(
    Guid Id,
    string Slug,
    string Name,
    decimal HoursPerWeek,
    WorkspaceRole Role,
    int Seats,
    int Guests,
    int? GuestLimit,
    bool CanManageBilling,
    bool TimeRegistration,
    int Agents = 0,
    int? AgentLimit = null,
    VoiceReportSetting? VoiceReports = null);

/// <param name="Email">Who to invite.</param>
/// <param name="Role">Role they get on accepting.</param>
/// <param name="CanManageBilling">Grant billing access (see usage and cost, manage the subscription).</param>
public sealed record InviteMemberRequest(
    [Required, EmailAddress, StringLength(320)] string Email,
    WorkspaceRole Role,
    bool? CanManageBilling = null);

/// <param name="Role">New role; unchanged when omitted.</param>
/// <param name="CanManageBilling">Grant or revoke billing access; unchanged when omitted. People only.</param>
public sealed record UpdateMemberRequest(WorkspaceRole? Role = null, bool? CanManageBilling = null);

/// <param name="Email">Where to send the invite. Omit to use the email the placeholder came with from the source.</param>
/// <param name="Role">Role they get on accepting.</param>
/// <param name="CanManageBilling">Grant billing access (see usage and cost, manage the subscription).</param>
public sealed record InvitePlaceholderRequest(
    WorkspaceRole Role,
    [EmailAddress, StringLength(320)] string? Email = null,
    bool? CanManageBilling = null);

/// <param name="IntoMemberId">The person who gets the placeholder's history: an active person or another placeholder.</param>
public sealed record MergePlaceholderRequest(Guid IntoMemberId);

/// <param name="Id">Member id.</param>
/// <param name="Kind">Human or agent.</param>
/// <param name="Name">Display name; the agent name for agents, the email for pending invites.</param>
/// <param name="Email">Email for humans and invites; for a placeholder, the one from the source if it had one.</param>
/// <param name="Role">Workspace role.</param>
/// <param name="CanManageBilling">Billing access granted by an Owner. Owners have billing access regardless.</param>
/// <param name="Status">Invited, active, deactivated or placeholder (a person from an import, with no login and no seat).</param>
/// <param name="OwnerName">For agents: the person the agent acts for.</param>
/// <param name="JoinedAt">When the member became active.</param>
public sealed record MemberResponse(
    Guid Id,
    MemberKind Kind,
    string Name,
    string? Email,
    WorkspaceRole Role,
    bool CanManageBilling,
    MemberStatus Status,
    string? OwnerName,
    DateTimeOffset? JoinedAt);

/// <param name="MemberId">Id to accept the invite with.</param>
/// <param name="WorkspaceSlug">Workspace URL id.</param>
/// <param name="WorkspaceName">Workspace name.</param>
/// <param name="Role">Role you get on accepting.</param>
/// <param name="InvitedAt">When the invite was sent.</param>
public sealed record InviteResponse(Guid MemberId, string WorkspaceSlug, string WorkspaceName, WorkspaceRole Role, DateTimeOffset InvitedAt);

public enum WorkspaceAccessOutcome
{
    Allowed,
    NotFound,
    Deactivated,
}

public sealed record WorkspaceAccess(
    WorkspaceAccessOutcome Outcome, Guid WorkspaceId, Guid MemberId, WorkspaceRole Role, bool CanManageBilling = false)
{
    public static readonly WorkspaceAccess NotFound = new(WorkspaceAccessOutcome.NotFound, Guid.Empty, Guid.Empty, default);
    public static readonly WorkspaceAccess Deactivated = new(WorkspaceAccessOutcome.Deactivated, Guid.Empty, Guid.Empty, default);
}

public enum MemberChangeResult
{
    Ok,
    NotFound,
    LastOwner,
    AlreadyMember,
    GuestLimitReached,
    BillingAccessHumansOnly,
    IsPlaceholder,
    EmailRequired,
    InvalidMergeTarget,
    ImportRunning,
}

public enum CreateWorkspaceResult
{
    Created,
    SlugTaken,

    /// <summary>The private beta is invite-only and the user holds no unused invite (task 040).</summary>
    InviteRequired,
}

/// <summary>Guests counted against the cap, and the cap, when a new guest is refused.</summary>
public sealed record GuestLimit(int Guests, int Limit);

/// <summary>Configuration section <c>Members</c>.</summary>
public sealed class MembersOptions
{
    public const string Section = "Members";

    /// <summary>Free guests allowed per seat (ADR-013): 5 on hosted Kupro. Unset: no cap (self-hosted).</summary>
    public int? GuestsPerSeat { get; set; }

    /// <summary>Agents included per seat (ADR-013): 1 on hosted Kupro. Unset: no cap (self-hosted). Read by <see cref="IEntitlements"/>.</summary>
    public int? AgentsPerSeat { get; set; }
}

/// <summary>Workspaces, members, invites and seats (task 003). Owns the Workspace and Member entities.</summary>
public sealed partial class WorkspaceService(
    IDbContextFactory<KuproDbContext> dbFactory,
    WorkspaceContext workspace,
    EmailOutbox outbox,
    TimeProvider clock,
    IOptions<MembersOptions> options,
    WorkspaceConnections connections,
    WorkspaceCache cache,
    IEntitlements entitlements,
    IOptions<VoiceReportOptions> voiceReports,
    ObjectStorage storage,
    IConfiguration configuration)
{
    public const decimal DefaultHoursPerWeek = 37m;

    /// <summary>A seat (ADR-013): an active human Owner or Member.</summary>
    internal static readonly Expression<Func<Member, bool>> IsSeat = m =>
        m.Kind == MemberKind.Human && m.Status == MemberStatus.Active
        && (m.Role == WorkspaceRole.Owner || m.Role == WorkspaceRole.Member);

    /// <summary>
    /// An agent under the cap (ADR-013): an active agent member. The meeting agent and the feedback widget's agent are
    /// Kupro's own, not ones a person pilots, so they are never counted.
    /// </summary>
    internal static readonly Expression<Func<Member, bool>> IsActiveAgent = m =>
        m.Kind == MemberKind.Agent && m.Status == MemberStatus.Active && m.AgentName != Meetings.MeetingService.AgentName
        && m.AgentName != Feedback.FeedbackKeyService.AgentName;

    /// <summary>A guest under the cap (ADR-013): an active guest or a pending guest invite.</summary>
    private static readonly Expression<Func<Member, bool>> IsGuest = m =>
        m.Kind == MemberKind.Human && m.Role == WorkspaceRole.Guest
        && (m.Status == MemberStatus.Active || m.Status == MemberStatus.Invited);

    /// <summary>Billing access (ADR-013): Owners, and people an Owner granted it. Agents never have it.</summary>
    public static bool HasBillingAccess(WorkspaceRole role, bool canManageBilling) =>
        role == WorkspaceRole.Owner || canManageBilling;

    /// <summary>Decides whether the caller may act in the workspace and as whom. One query per request.</summary>
    public async Task<WorkspaceAccess> ResolveAccessAsync(
        string slug, Guid userId, string? agentName, Guid? tokenWorkspaceId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // The tenant is being resolved here, so no workspace filter can apply yet.
        var members = db.Members.IgnoreQueryFilters([KuproDbContext.TenantFilter]);
        var row = await db.Workspaces.AsNoTracking()
            .Where(w => w.Slug == slug)
            .Select(w => new
            {
                w.Id,
                Human = members
                    .Where(m => m.WorkspaceId == w.Id && m.Kind == MemberKind.Human && m.UserId == userId)
                    .Select(m => new { m.Id, m.Role, m.Status, m.CanManageBilling })
                    .FirstOrDefault(),
                Agent = members
                    .Where(m => m.WorkspaceId == w.Id && m.Kind == MemberKind.Agent && m.AgentName == agentName
                                && m.UserId == userId)
                    .Select(m => new { m.Id, m.Status })
                    .FirstOrDefault(),
            })
            .SingleOrDefaultAsync(ct);

        if (row is null || (tokenWorkspaceId is not null && tokenWorkspaceId != row.Id)
            || row.Human is null || row.Human.Status == MemberStatus.Invited)
        {
            return WorkspaceAccess.NotFound;
        }

        if (row.Human.Status == MemberStatus.Deactivated)
        {
            return WorkspaceAccess.Deactivated;
        }

        if (agentName is null)
        {
            return new WorkspaceAccess(WorkspaceAccessOutcome.Allowed, row.Id, row.Human.Id, row.Human.Role,
                HasBillingAccess(row.Human.Role, row.Human.CanManageBilling));
        }

        if (row.Agent is null)
        {
            return WorkspaceAccess.NotFound;
        }

        // Agents never administer the workspace: they get their owner's role, capped at Member, and no billing access.
        var agentRole = row.Human.Role > WorkspaceRole.Member ? WorkspaceRole.Member : row.Human.Role;
        return row.Agent.Status == MemberStatus.Active
            ? new WorkspaceAccess(WorkspaceAccessOutcome.Allowed, row.Id, row.Agent.Id, agentRole)
            : WorkspaceAccess.Deactivated;
    }

    /// <summary>
    /// Creates a workspace with the caller as Owner. While the beta is invite-only, it uses the caller's invite in the
    /// same transaction (task 040), so one invite makes one workspace.
    /// </summary>
    public async Task<(CreateWorkspaceResult Result, WorkspaceSummary? Created)> CreateAsync(
        Guid userId, CreateWorkspaceRequest request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var created = new Workspace
        {
            Id = Guid.CreateVersion7(),
            Slug = request.Slug,
            Name = request.Name.Trim(),
            HoursPerWeek = DefaultHoursPerWeek,
            CreatedAt = now,
        };

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (!await entitlements.CanCreateWorkspaceAsync(userId, ct))
        {
            return (CreateWorkspaceResult.InviteRequired, null);
        }

        if (await db.Workspaces.AnyAsync(w => w.Slug == request.Slug, ct))
        {
            return (CreateWorkspaceResult.SlugTaken, null);
        }

        db.Workspaces.Add(created);
        db.Members.Add(NewMember(created.Id, MemberKind.Human, userId, WorkspaceRole.Owner, MemberStatus.Active, now));
        try
        {
            // Retrying execution strategy: the transaction must run inside it as one retriable unit.
            var result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await db.SaveChangesAsync(ct);
                if (!await entitlements.UseWorkspaceAllowanceAsync(db, userId, created.Id, ct))
                {
                    return CreateWorkspaceResult.InviteRequired;
                }

                await tx.CommitAsync(ct);
                return CreateWorkspaceResult.Created;
            });
            if (result != CreateWorkspaceResult.Created)
            {
                return (result, null);
            }
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return (CreateWorkspaceResult.SlugTaken, null);
        }

        return (CreateWorkspaceResult.Created, new WorkspaceSummary(created.Id, created.Slug, created.Name, WorkspaceRole.Owner));
    }

    /// <summary>Workspaces the user is an active member of.</summary>
    /// <param name="tokenWorkspaceId">The workspace the caller's API token is limited to; it lists only that one.</param>
    public async Task<IReadOnlyList<WorkspaceSummary>> ListMineAsync(Guid userId, Guid? tokenWorkspaceId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // Spans workspaces by design: the list a user picks a workspace from. Restricted to the user's own memberships.
        return await (
                from m in db.Members.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking()
                where m.UserId == userId && m.Kind == MemberKind.Human && m.Status == MemberStatus.Active
                where tokenWorkspaceId == null || m.WorkspaceId == tokenWorkspaceId
                join w in db.Workspaces on m.WorkspaceId equals w.Id
                orderby w.Name
                select new WorkspaceSummary(w.Id, w.Slug, w.Name, m.Role))
            .ToListAsync(ct);
    }

    public async Task<WorkspaceResponse> GetAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var id = workspace.RequireWorkspaceId();
        var row = await db.Workspaces.AsNoTracking()
            .Where(w => w.Id == id)
            .Select(w => new
            {
                w.Slug,
                w.Name,
                w.HoursPerWeek,
                w.TimeRegistration,
                w.VoiceReports,
                Seats = db.Members.Count(IsSeat),
                Guests = db.Members.Count(IsGuest),
                Agents = db.Members.Count(IsActiveAgent),
            })
            .SingleAsync(ct);
        return new WorkspaceResponse(id, row.Slug, row.Name, row.HoursPerWeek, workspace.Role, row.Seats, row.Guests,
            row.Seats * options.Value.GuestsPerSeat, workspace.CanManageBilling, row.TimeRegistration, row.Agents,
            row.Seats * entitlements.AgentsPerSeat, VoiceReportService.Offer(row.VoiceReports, voiceReports.Value, storage));
    }

    public async Task<WorkspaceResponse> UpdateAsync(UpdateWorkspaceRequest request, CancellationToken ct)
    {
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var current = await db.Workspaces.SingleAsync(w => w.Id == workspace.RequireWorkspaceId(), ct);
            current.Name = request.Name?.Trim() ?? current.Name;
            current.HoursPerWeek = request.HoursPerWeek ?? current.HoursPerWeek;
            current.TimeRegistration = request.TimeRegistration ?? current.TimeRegistration;
            current.VoiceReports = request.VoiceReports ?? current.VoiceReports;
            await db.SaveChangesAsync(ct);
        }

        // No realtime event for this write, so nothing else invalidates: the plan's supply uses hours per week.
        cache.Invalidate();
        return await GetAsync(ct);
    }

    /// <summary>Seats as defined in ADR-013: active human Owners and Members.</summary>
    public async Task<int> CountSeatsAsync(CancellationToken ct) => (await GetAsync(ct)).Seats;

    public async Task<IReadOnlyList<MemberResponse>> ListMembersAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Members.AsNoTracking()
            .LeftJoin(db.Users, m => m.UserId, u => (Guid?)u.Id, (m, u) => new { Member = m, User = u })
            .OrderBy(x => x.Member.Status).ThenBy(x => x.Member.Kind).ThenBy(x => x.Member.CreatedAt)
            .Select(x => new MemberResponse(
                x.Member.Id,
                x.Member.Kind,
                x.Member.Kind == MemberKind.Agent ? x.Member.AgentName!
                    : x.User != null ? x.User.DisplayName : x.Member.DisplayName ?? x.Member.InviteEmail!,
                x.Member.Kind == MemberKind.Agent ? null : x.User != null ? x.User.Email : x.Member.InviteEmail ?? x.Member.PlaceholderEmail,
                x.Member.Role,
                x.Member.CanManageBilling,
                x.Member.Status,
                x.Member.Kind == MemberKind.Agent && x.User != null ? x.User.DisplayName : null,
                x.Member.JoinedAt))
            .ToListAsync(ct);
    }

    /// <summary>
    /// Invites by email; the invitee joins when they accept. Sends the invite email after saving. A guest invite past
    /// the guest cap is refused with the count and cap.
    /// </summary>
    public async Task<(MemberChangeResult Result, MemberResponse? Member, GuestLimit? Limit)> InviteAsync(
        InviteMemberRequest request, CancellationToken ct)
    {
        var inviteEmail = request.Email.Trim().ToLowerInvariant();
        var workspaceId = workspace.RequireWorkspaceId();
        var now = clock.GetUtcNow();
        Member invite;
        OutboxMessage email;

        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            if (await IsEmailTakenAsync(db, inviteEmail, ct))
            {
                return (MemberChangeResult.AlreadyMember, null, null);
            }

            invite = NewMember(workspaceId, MemberKind.Human, null, request.Role, MemberStatus.Invited, now);
            invite.InviteEmail = inviteEmail;
            invite.CanManageBilling = request.CanManageBilling ?? false;
            db.Members.Add(invite);
            email = await AddInviteEmailAsync(db, invite, inviteEmail, ct);
            var limit = await SaveUnlessGuestLimitAsync(db, invite, request.Role == WorkspaceRole.Guest, accepting: false, ct);
            if (limit is not null)
            {
                return (MemberChangeResult.GuestLimitReached, null, limit);
            }
        }

        await outbox.SendAsync([email]);

        return (MemberChangeResult.Ok, new MemberResponse(
            invite.Id, invite.Kind, inviteEmail, inviteEmail, invite.Role, invite.CanManageBilling, invite.Status, null, null),
            null);
    }

    /// <summary>
    /// Adds a person from an imported tracker to the caller's DbContext, so it commits with the import's batch: no
    /// login, no seat, outside the guest cap (ADR-013). Its role only matters once it is invited.
    /// </summary>
    internal Member AddPlaceholder(KuproDbContext db, string displayName, string? placeholderEmail)
    {
        var placeholder = NewMember(workspace.RequireWorkspaceId(), MemberKind.Human, null, WorkspaceRole.Member,
            MemberStatus.Placeholder, clock.GetUtcNow());
        placeholder.DisplayName = displayName.Trim();
        placeholder.PlaceholderEmail = placeholderEmail?.Trim().ToLowerInvariant();
        db.Members.Add(placeholder);
        return placeholder;
    }

    /// <summary>
    /// Invites the person behind a placeholder. The same row becomes the invite, then the active member, so the
    /// history they brought along follows them (ADR-019). Counts under the guest cap like any invite.
    /// </summary>
    public async Task<(MemberChangeResult Result, MemberResponse? Member, GuestLimit? Limit)> InvitePlaceholderAsync(
        Guid memberId, InvitePlaceholderRequest request, CancellationToken ct)
    {
        string inviteEmail;
        Member invite;
        OutboxMessage email;

        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var placeholder = await db.Members.SingleOrDefaultAsync(m => m.Id == memberId && m.Status == MemberStatus.Placeholder, ct);
            if (placeholder is null)
            {
                return (MemberChangeResult.NotFound, null, null);
            }

            if ((request.Email?.Trim().ToLowerInvariant() ?? placeholder.PlaceholderEmail) is not { } address)
            {
                return (MemberChangeResult.EmailRequired, null, null);
            }

            inviteEmail = address;
            if (await IsEmailTakenAsync(db, inviteEmail, ct))
            {
                return (MemberChangeResult.AlreadyMember, null, null);
            }

            invite = placeholder;
            invite.Status = MemberStatus.Invited;
            invite.InviteEmail = inviteEmail;
            invite.PlaceholderEmail = null;
            invite.Role = request.Role;
            invite.CanManageBilling = request.CanManageBilling ?? false;
            email = await AddInviteEmailAsync(db, invite, inviteEmail, ct);
            var limit = await SaveUnlessGuestLimitAsync(db, invite, request.Role == WorkspaceRole.Guest, accepting: false, ct);
            if (limit is not null)
            {
                return (MemberChangeResult.GuestLimitReached, null, limit);
            }
        }

        await outbox.SendAsync([email]);

        return (MemberChangeResult.Ok, new MemberResponse(
            invite.Id, invite.Kind, invite.DisplayName!, inviteEmail, invite.Role, invite.CanManageBilling, invite.Status, null, null),
            null);
    }

    /// <summary>
    /// Merges a placeholder into a person who is already here: every reference moves to them in one transaction, then
    /// the placeholder row is deleted (ADR-019).
    /// </summary>
    public async Task<MemberChangeResult> MergePlaceholderAsync(Guid memberId, MergePlaceholderRequest request, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (!await db.Members.AnyAsync(m => m.Id == memberId && m.Status == MemberStatus.Placeholder, ct))
        {
            return MemberChangeResult.NotFound;
        }

        var into = request.IntoMemberId;
        var validTarget = into != memberId && await db.Members.AnyAsync(m => m.Id == into && m.Kind == MemberKind.Human
            && (m.Status == MemberStatus.Active || m.Status == MemberStatus.Placeholder), ct);
        if (!validTarget)
        {
            return MemberChangeResult.InvalidMergeTarget;
        }

        // A running import holds placeholder ids for the people it writes; deleting one under it fails the run.
        if (await db.ImportRuns.AnyAsync(r => r.Kind == ImportRunKind.Commit && (r.State == ImportRunState.Queued || r.State == ImportRunState.Running), ct))
        {
            return MemberChangeResult.ImportRunning;
        }

        // Retrying execution strategy: the transaction must run inside it as one retriable unit.
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await MemberMerge.MoveReferencesAsync(db, workspace.RequireWorkspaceId(), memberId, into, ct);
            await db.Members.Where(m => m.Id == memberId).ExecuteDeleteAsync(ct);
            await tx.CommitAsync(ct);
        });

        // No realtime event for this write: the plan shows assignees by member.
        cache.Invalidate();
        return MemberChangeResult.Ok;
    }

    private static Task<bool> IsEmailTakenAsync(KuproDbContext db, string inviteEmail, CancellationToken ct) =>
        db.Members.AnyAsync(m =>
            (m.Status == MemberStatus.Invited && m.InviteEmail == inviteEmail)
            || (m.Kind == MemberKind.Human && m.Status != MemberStatus.Invited
                && db.Users.Any(u => u.Id == m.UserId && u.Email == inviteEmail)), ct);

    /// <summary>Queued with the invite, so it is saved only if the invite is (ADR-025). The invite also shows when they sign in.</summary>
    private async Task<OutboxMessage> AddInviteEmailAsync(KuproDbContext db, Member invite, string inviteEmail, CancellationToken ct)
    {
        var workspaceName = await db.Workspaces.Where(w => w.Id == invite.WorkspaceId).Select(w => w.Name).SingleAsync(ct);
        // An import invites with nobody signed in: then an Owner's language, and no name.
        var inviter = await db.Members.AsNoTracking()
            .Where(m => m.Kind == MemberKind.Human && m.Status == MemberStatus.Active && (m.Id == workspace.MemberId || m.Role == WorkspaceRole.Owner))
            .OrderByDescending(m => m.Id == workspace.MemberId).ThenBy(m => m.CreatedAt)
            .SelectMany(m => db.Users.Where(u => u.Id == m.UserId).Select(u => new { m.Id, Name = m.DisplayName ?? u.DisplayName, u.Locale }))
            .FirstOrDefaultAsync(ct);
        // Their own language if they already use Kupro.
        var locale = await db.Users.Where(u => u.Email == inviteEmail).Select(u => u.Locale).FirstOrDefaultAsync(ct) ?? inviter?.Locale ?? "en";
        return outbox.Add(db, InviteMail.For(inviteEmail, locale, workspaceName, inviter?.Id == workspace.MemberId ? inviter.Name : null,
            configuration["Api:PublicUrl"], invite.Id), EmailKinds.MemberInvite);
    }

    /// <summary>
    /// Changes a person's role or billing access. Demoting someone to Guest counts as a new guest under the cap.
    /// </summary>
    public async Task<(MemberChangeResult Result, GuestLimit? Limit)> UpdateMemberAsync(
        Guid memberId, UpdateMemberRequest request, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var member = await db.Members.SingleOrDefaultAsync(m => m.Id == memberId, ct);
        if (member is null)
        {
            return (MemberChangeResult.NotFound, null);
        }

        if (member.Kind == MemberKind.Agent)
        {
            // An agent's role follows its owner's, and billing access is for people only.
            return (request.CanManageBilling is null ? MemberChangeResult.NotFound : MemberChangeResult.BillingAccessHumansOnly, null);
        }

        if (member.Status == MemberStatus.Placeholder)
        {
            return (MemberChangeResult.IsPlaceholder, null);
        }

        var role = request.Role ?? member.Role;
        if (member.Role == WorkspaceRole.Owner && role != WorkspaceRole.Owner && await IsLastOwnerAsync(db, member, ct))
        {
            return (MemberChangeResult.LastOwner, null);
        }

        var becomesGuest = role == WorkspaceRole.Guest && member.Role != WorkspaceRole.Guest
                           && member.Status != MemberStatus.Deactivated;
        member.Role = role;
        member.CanManageBilling = request.CanManageBilling ?? member.CanManageBilling;
        var limit = await SaveUnlessGuestLimitAsync(db, member, becomesGuest, accepting: false, ct);
        return limit is null ? (MemberChangeResult.Ok, null) : (MemberChangeResult.GuestLimitReached, limit);
    }

    /// <summary>
    /// Deactivates a member (never deletes). A human's agents in this workspace are deactivated with them, and their
    /// tokens for this workspace are revoked in the same transaction (ADR-013 IMP-002).
    /// </summary>
    public async Task<MemberChangeResult> DeactivateMemberAsync(Guid memberId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var member = await db.Members.SingleOrDefaultAsync(m => m.Id == memberId, ct);
        if (member is null)
        {
            return MemberChangeResult.NotFound;
        }

        if (member.Status == MemberStatus.Deactivated)
        {
            return MemberChangeResult.Ok;
        }

        if (member.Status == MemberStatus.Placeholder)
        {
            return MemberChangeResult.IsPlaceholder;
        }

        if (member.Role == WorkspaceRole.Owner && member.Kind == MemberKind.Human && await IsLastOwnerAsync(db, member, ct))
        {
            return MemberChangeResult.LastOwner;
        }

        var now = clock.GetUtcNow();
        // Retrying execution strategy: the transaction must run inside it as one retriable unit.
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await DeactivateWithTokensAsync(db, member, now, ct);
            await tx.CommitAsync(ct);
        });

        if (member.UserId is { } userId)
        {
            await connections.EvictAsync(member.WorkspaceId, userId, member.Kind == MemberKind.Agent ? member.AgentName : null);
        }

        return MemberChangeResult.Ok;
    }

    private static async Task DeactivateWithTokensAsync(
        KuproDbContext db, Member member, DateTimeOffset now, CancellationToken ct)
    {
        var affected = db.Members.Where(m => m.Id == member.Id
            || (member.Kind == MemberKind.Human && m.Kind == MemberKind.Agent && m.UserId == member.UserId));
        await affected.ExecuteUpdateAsync(s => s
            .SetProperty(m => m.Status, MemberStatus.Deactivated)
            .SetProperty(m => m.DeactivatedAt, now), ct);

        if (member.UserId is { } userId)
        {
            var tokens = db.ApiTokens.Where(t => t.WorkspaceId == member.WorkspaceId && t.UserId == userId && t.RevokedAt == null);
            if (member.Kind == MemberKind.Agent)
            {
                tokens = tokens.Where(t => t.AgentName == member.AgentName);
            }

            await tokens.ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        }
    }

    /// <summary>Pending invites addressed to the user's verified email, across workspaces.</summary>
    public async Task<IReadOnlyList<InviteResponse>> ListInvitesAsync(Guid userId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var email = await VerifiedEmailAsync(db, userId, ct);
        if (email is null)
        {
            return [];
        }

        // Invites are addressed to a person, not a workspace the caller is in yet: cross-tenant by design,
        // restricted to invites for the caller's own verified email.
        return await db.Members.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking()
            .Where(m => m.Status == MemberStatus.Invited && m.InviteEmail == email)
            .Join(db.Workspaces, m => m.WorkspaceId, w => w.Id,
                (m, w) => new InviteResponse(m.Id, w.Slug, w.Name, m.Role, m.CreatedAt))
            .ToListAsync(ct);
    }

    /// <summary>Joins the workspace. A guest invite is refused while the workspace is at its guest cap.</summary>
    public async Task<(MemberChangeResult Result, WorkspaceSummary? Joined, GuestLimit? Limit)> AcceptInviteAsync(
        Guid userId, Guid memberId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var email = await VerifiedEmailAsync(db, userId, ct);
        // Same cross-tenant reasoning as ListInvitesAsync.
        var invite = email is null ? null : await db.Members.IgnoreQueryFilters([KuproDbContext.TenantFilter])
            .SingleOrDefaultAsync(m => m.Id == memberId && m.Status == MemberStatus.Invited && m.InviteEmail == email, ct);
        if (invite is null)
        {
            return (MemberChangeResult.NotFound, null, null);
        }

        var alreadyMember = await db.Members.IgnoreQueryFilters([KuproDbContext.TenantFilter])
            .AnyAsync(m => m.WorkspaceId == invite.WorkspaceId && m.Kind == MemberKind.Human && m.UserId == userId, ct);
        if (alreadyMember)
        {
            return (MemberChangeResult.NotFound, null, null);
        }

        invite.UserId = userId;
        invite.Status = MemberStatus.Active;
        invite.JoinedAt = clock.GetUtcNow();
        invite.InviteEmail = null;
        invite.DisplayName = null; // Was a placeholder: from here on the user's own name shows on their history.
        var limit = await SaveUnlessGuestLimitAsync(db, invite, invite.Role == WorkspaceRole.Guest, accepting: true, ct);
        if (limit is not null)
        {
            return (MemberChangeResult.GuestLimitReached, null, limit);
        }

        var joined = await db.Workspaces.Where(w => w.Id == invite.WorkspaceId)
            .Select(w => new WorkspaceSummary(w.Id, w.Slug, w.Name, invite.Role))
            .SingleAsync(ct);
        return (MemberChangeResult.Ok, joined, null);
    }

    /// <summary>
    /// For agent tokens: the workspace id if the user may create an agent there (active Member or Owner), creating
    /// or reusing the agent member. Null if not allowed or the name belongs to another user's agent. A new agent past
    /// the agent cap (ADR-013) is refused with the count and cap; existing agents keep working.
    /// </summary>
    /// <param name="capped">False for the meeting agent: Kupro's own, outside the cap.</param>
    public async Task<(Guid? WorkspaceId, AgentLimit? Limit)> EnsureAgentMemberAsync(
        string slug, Guid userId, string agentName, bool capped, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // Called outside a workspace route (token creation), so the tenant is resolved explicitly from the slug.
        var members = db.Members.IgnoreQueryFilters([KuproDbContext.TenantFilter]);
        var workspaceId = await WorkspaceIdForActiveMemberAsync(db, slug, userId, WorkspaceRole.Member, ct);
        if (workspaceId is null)
        {
            return (null, null);
        }

        var agent = await members.SingleOrDefaultAsync(
            m => m.WorkspaceId == workspaceId && m.Kind == MemberKind.Agent && m.AgentName == agentName, ct);
        if (agent is not null)
        {
            return (agent.UserId == userId && agent.Status == MemberStatus.Active ? workspaceId : null, null);
        }

        var created = NewMember(workspaceId.Value, MemberKind.Agent, userId, WorkspaceRole.Member, MemberStatus.Active,
            clock.GetUtcNow());
        created.AgentName = agentName;
        db.Members.Add(created);
        if (entitlements.AgentsPerSeat is null || !capped)
        {
            await db.SaveChangesAsync(ct);
            return (workspaceId, null);
        }

        // Check and save under a per-workspace lock, so two parallel tokens can't both take the last place.
        var limit = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({"agents:" + workspaceId}, 0))", ct);
            var current = await entitlements.AgentLimitAsync(db, workspaceId.Value, ct);
            if (current is not null && current.Agents >= current.Limit)
            {
                return current;
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return null;
        });
        return limit is null ? (workspaceId, null) : (null, limit);
    }

    /// <summary>Workspace id for a personal token scoped to a workspace the user is active in.</summary>
    public async Task<Guid?> WorkspaceIdForMemberAsync(string slug, Guid userId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await WorkspaceIdForActiveMemberAsync(db, slug, userId, WorkspaceRole.Guest, ct);
    }

    private static Task<Guid?> WorkspaceIdForActiveMemberAsync(
        KuproDbContext db, string slug, Guid userId, WorkspaceRole minimum, CancellationToken ct) =>
        // Resolving a tenant from its slug for the user's own membership.
        db.Members.IgnoreQueryFilters([KuproDbContext.TenantFilter])
            .Where(m => m.Kind == MemberKind.Human && m.UserId == userId && m.Status == MemberStatus.Active && m.Role >= minimum)
            .Join(db.Workspaces.Where(w => w.Slug == slug), m => m.WorkspaceId, w => w.Id, (m, w) => (Guid?)w.Id)
            .SingleOrDefaultAsync(ct);

    /// <summary>
    /// Saves the pending changes, unless <paramref name="candidate"/> becomes a guest past the cap: then nothing is saved
    /// and the count and cap are returned. Check and save run in one transaction under a per-workspace lock, so two
    /// parallel invites can't both take the last place.
    /// </summary>
    private async Task<GuestLimit?> SaveUnlessGuestLimitAsync(
        KuproDbContext db, Member candidate, bool becomesGuest, bool accepting, CancellationToken ct)
    {
        if (!becomesGuest || options.Value.GuestsPerSeat is not { } perSeat)
        {
            await db.SaveChangesAsync(ct);
            return null;
        }

        // Retrying execution strategy: the transaction must run inside it as one retriable unit.
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({"guests:" + candidate.WorkspaceId}, 0))", ct);

            // Accepting an invite runs outside a workspace route, so the workspace is named here, not by the filter.
            var others = db.Members.IgnoreQueryFilters([KuproDbContext.TenantFilter])
                .Where(m => m.WorkspaceId == candidate.WorkspaceId && m.Id != candidate.Id);
            var guests = others.Where(IsGuest);
            if (accepting)
            {
                // Invites keep their place in line: past the cap, the earliest pending invites get in first.
                guests = guests.Where(m => m.Status == MemberStatus.Active || m.CreatedAt < candidate.CreatedAt);
            }

            var limit = await others.CountAsync(IsSeat, ct) * perSeat;
            var count = await guests.CountAsync(ct);
            if (count >= limit)
            {
                return new GuestLimit(count, limit);
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return null;
        });
    }

    private static Task<string?> VerifiedEmailAsync(KuproDbContext db, Guid userId, CancellationToken ct) =>
        db.Users.Where(u => u.Id == userId && u.EmailVerified).Select(u => u.Email).SingleOrDefaultAsync(ct);

    private static async Task<bool> IsLastOwnerAsync(KuproDbContext db, Member member, CancellationToken ct) =>
        !await db.Members.AnyAsync(m => m.Id != member.Id && m.Kind == MemberKind.Human
                                        && m.Role == WorkspaceRole.Owner && m.Status == MemberStatus.Active, ct);

    private static Member NewMember(
        Guid workspaceId, MemberKind kind, Guid? userId, WorkspaceRole role, MemberStatus status, DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            WorkspaceId = workspaceId,
            Kind = kind,
            UserId = userId,
            Role = role,
            Status = status,
            CreatedAt = now,
            JoinedAt = status == MemberStatus.Active ? now : null,
        };
}
