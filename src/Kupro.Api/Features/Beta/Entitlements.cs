using Kupro.Api.Data;
using Kupro.Api.Features.Workspaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kupro.Api.Features.Beta;

/// <summary>Configuration section <c>Beta</c> (task 040). Unset, as when self-hosted: no gate, no waitlist emails.</summary>
public sealed class BetaOptions
{
    public const string Section = "Beta";

    /// <summary>Hosted Kupro's private beta: only people with an invite may create a workspace. Unset or empty: anyone can.</summary>
    public bool? InviteOnly { get; set; }

    /// <summary>The public website's URL (e.g. https://kupro.dk): the only origin allowed to post the waitlist form, and
    /// where links in waitlist emails go.</summary>
    public string? SiteUrl { get; set; }

    /// <summary>Waitlist requests one address may make in an hour.</summary>
    public int WaitlistRequestsPerHour { get; set; } = 10;

    /// <summary>Where hours requests are announced (task 043), e.g. contact@kupro.dk. Unset: only a log line.</summary>
    public string? OperatorEmail { get; set; }

    /// <summary>A workspace's first hours request is granted at once with this share of its monthly seat allowance,
    /// rounded up to whole hours (task 043). 0 turns it off.</summary>
    public int FirstGrantPercent { get; set; } = 50;
}

/// <summary>A new agent refused at the cap: active agents and the cap (seats × agents per seat).</summary>
public sealed record AgentLimit(int Agents, int Limit);

/// <summary>
/// What a workspace or user may have (ADR-013, ADR-024): the one seam billing grows behind. Without <c>Beta</c> or
/// <c>Members:AgentsPerSeat</c> configuration, as when self-hosted, everything is allowed and agents are unlimited.
/// </summary>
public interface IEntitlements
{
    /// <summary>Agents allowed per seat; null when uncapped.</summary>
    int? AgentsPerSeat { get; }

    /// <summary>Whether creating a workspace needs a beta invite.</summary>
    bool WorkspacesNeedInvite { get; }

    /// <summary>Whether the user may create a workspace now, for display; <see cref="UseWorkspaceAllowanceAsync"/> decides.</summary>
    Task<bool> CanCreateWorkspaceAsync(Guid userId, CancellationToken ct);

    /// <summary>
    /// Inside the transaction that creates <paramref name="workspaceId"/>, after it is saved: takes what lets the user
    /// create it (a bound, unused invite while the beta is invite-only). False: not allowed, roll back.
    /// </summary>
    Task<bool> UseWorkspaceAllowanceAsync(KuproDbContext db, Guid userId, Guid workspaceId, CancellationToken ct);

    /// <summary>Active agents and the cap, or null when uncapped. Seats and agents are counted in <paramref name="workspaceId"/>.</summary>
    Task<AgentLimit?> AgentLimitAsync(KuproDbContext db, Guid workspaceId, CancellationToken ct);
}

public sealed class Entitlements(
    IDbContextFactory<KuproDbContext> dbFactory,
    IOptions<BetaOptions> beta,
    IOptions<MembersOptions> members,
    TimeProvider clock) : IEntitlements
{
    public int? AgentsPerSeat => members.Value.AgentsPerSeat;

    public bool WorkspacesNeedInvite => beta.Value.InviteOnly == true;

    public async Task<bool> CanCreateWorkspaceAsync(Guid userId, CancellationToken ct)
    {
        if (!WorkspacesNeedInvite)
        {
            return true;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await UsableInvites(db, userId).AnyAsync(ct);
    }

    public async Task<bool> UseWorkspaceAllowanceAsync(KuproDbContext db, Guid userId, Guid workspaceId, CancellationToken ct)
    {
        if (!WorkspacesNeedInvite)
        {
            return true;
        }

        // Two parallel creates by one user must not both use the same invite.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"beta-invite:" + userId}, 0))", ct);
        var invite = await UsableInvites(db, userId).OrderBy(i => i.BoundAt).Select(i => (Guid?)i.Id).FirstOrDefaultAsync(ct);
        if (invite is null)
        {
            return false;
        }

        var now = clock.GetUtcNow();
        await db.BetaInvites.Where(i => i.Id == invite)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.UsedAt, now).SetProperty(i => i.CreatedWorkspaceId, workspaceId), ct);
        return true;
    }

    public async Task<AgentLimit?> AgentLimitAsync(KuproDbContext db, Guid workspaceId, CancellationToken ct)
    {
        if (AgentsPerSeat is not { } perSeat)
        {
            return null;
        }

        // Called on token creation, outside a workspace route: the workspace is named here, not by the filter.
        var members = db.Members.IgnoreQueryFilters([KuproDbContext.TenantFilter]).Where(m => m.WorkspaceId == workspaceId);
        var seats = await members.CountAsync(WorkspaceService.IsSeat, ct);
        var agents = await members.CountAsync(WorkspaceService.IsActiveAgent, ct);
        return new AgentLimit(agents, seats * perSeat);
    }

    /// <summary>Invites bound to the user and not used yet. A bound invite doesn't expire; voiding stops it.</summary>
    private static IQueryable<BetaInvite> UsableInvites(KuproDbContext db, Guid userId) =>
        db.BetaInvites.Where(i => i.BoundUserId == userId && i.UsedAt == null && i.VoidedAt == null);
}
