using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Kupro.Api.Data;
using Kupro.Api.Features.Ai;
using Kupro.Api.Features.Beta;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Outbox;
using Kupro.Api.Features.Workspaces;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Operators;

/// <param name="Id">Workspace id.</param>
/// <param name="Name">Display name.</param>
/// <param name="Slug">URL id.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="Owners">Emails of its active owners.</param>
/// <param name="Seats">Active human owners and members.</param>
/// <param name="Guests">Active guests and pending guest invites.</param>
/// <param name="Agents">Active agents (the meeting agent not counted).</param>
/// <param name="AgentLimit">The agent cap, or null when uncapped.</param>
/// <param name="BetaSince">When it was created with a beta invite; null for a workspace from before the gate.</param>
/// <param name="AiSpendEuro">Kupro-paid AI usage this month, in euros (ADR-013): meetings and voice together.</param>
/// <param name="OwnAiKey">The workspace connected its own AI key (ADR-022): its usage costs Kupro nothing.</param>
/// <param name="LastActivity">The latest change to any of its issues.</param>
public sealed record OperatorWorkspace(
    Guid Id,
    string Name,
    string Slug,
    DateTimeOffset CreatedAt,
    IReadOnlyList<string> Owners,
    int Seats,
    int Guests,
    int Agents,
    int? AgentLimit,
    DateTimeOffset? BetaSince,
    decimal AiSpendEuro,
    bool OwnAiKey,
    DateTimeOffset? LastActivity);

/// <param name="Workspace">The same counts as in the list.</param>
/// <param name="Invite">The beta invite it was created with, if any.</param>
/// <param name="Actions">Operator actions on this workspace, newest first.</param>
public sealed record OperatorWorkspaceDetail(OperatorWorkspace Workspace, OperatorInvite? Invite, IReadOnlyList<OperatorLogEntry> Actions);

/// <param name="Items">This page.</param>
/// <param name="Total">Rows matching the filters.</param>
/// <param name="NextCursor">Pass as <c>cursor</c> for the next page; null on the last.</param>
public sealed record OperatorWorkspacePage(IReadOnlyList<OperatorWorkspace> Items, int Total, string? NextCursor);

public enum WaitlistStatus
{
    /// <summary>Signed up, never clicked the confirmation link.</summary>
    Unconfirmed,

    /// <summary>Confirmed, no live invite: can be invited.</summary>
    Waiting,

    /// <summary>An invite is out and not opened yet.</summary>
    Invited,

    /// <summary>Opened their invite: the entry moved to the invite record.</summary>
    Accepted,
}

/// <param name="EntryId">The waitlist entry; null once accepted (the entry is removed then).</param>
/// <param name="InviteId">The latest invite, if any.</param>
/// <param name="Email">Their email.</param>
/// <param name="Language"><c>en</c> or <c>da</c>.</param>
/// <param name="TeamSize">How many would use Kupro.</param>
/// <param name="CurrentTool">The tracker used today.</param>
/// <param name="AiAgents">Whether they use AI coding agents.</param>
/// <param name="SwitchReason">What would make them switch.</param>
/// <param name="JoinedAt">When they signed up.</param>
/// <param name="ConfirmedAt">When they confirmed.</param>
/// <param name="InvitedAt">When the latest invite was sent.</param>
/// <param name="AcceptedAt">When they opened the invite signed in.</param>
/// <param name="Status">Where they are in the line.</param>
public sealed record OperatorWaitlistRow(
    Guid? EntryId,
    Guid? InviteId,
    string Email,
    string Language,
    TeamSize? TeamSize,
    CurrentTool? CurrentTool,
    AiAgentUse? AiAgents,
    string? SwitchReason,
    DateTimeOffset? JoinedAt,
    DateTimeOffset? ConfirmedAt,
    DateTimeOffset? InvitedAt,
    DateTimeOffset? AcceptedAt,
    WaitlistStatus Status);

/// <param name="Unconfirmed">Not confirmed yet.</param>
/// <param name="Waiting">Confirmed and waiting for an invite.</param>
/// <param name="Invited">Invite out.</param>
/// <param name="Accepted">In the beta.</param>
public sealed record WaitlistCounts(int Unconfirmed, int Waiting, int Invited, int Accepted);

/// <param name="Items">This page, oldest sign-up first.</param>
/// <param name="Total">Rows matching the filters.</param>
/// <param name="NextCursor">Pass as <c>cursor</c> for the next page; null on the last.</param>
/// <param name="Counts">The whole list by status, ignoring the filters.</param>
public sealed record OperatorWaitlistPage(IReadOnlyList<OperatorWaitlistRow> Items, int Total, string? NextCursor, WaitlistCounts Counts);

public enum BetaInviteStatus
{
    /// <summary>Sent, the link not opened yet.</summary>
    Pending,

    /// <summary>The link was not opened within 30 days; re-send for a new one.</summary>
    Expired,

    /// <summary>Opened by a signed-in person; they can create a workspace.</summary>
    Accepted,

    /// <summary>Their workspace exists.</summary>
    Used,

    /// <summary>Voided by an operator.</summary>
    Voided,
}

/// <param name="Id">Invite id.</param>
/// <param name="Email">Where it was sent.</param>
/// <param name="Language">The email's language.</param>
/// <param name="Note">The operator's note.</param>
/// <param name="FromWaitlist">Sent to a waitlist entry, not a direct invite.</param>
/// <param name="SentAt">Last sent.</param>
/// <param name="ExpiresAt">The link stops working then, unless opened.</param>
/// <param name="InvitedBy">The operator's name.</param>
/// <param name="Status">Pending, expired, accepted, used or voided.</param>
/// <param name="AcceptedAt">When it was opened signed in.</param>
/// <param name="UsedAt">When its workspace was created.</param>
/// <param name="WorkspaceSlug">The workspace created with it.</param>
public sealed record OperatorInvite(
    Guid Id,
    string Email,
    string Language,
    string? Note,
    bool FromWaitlist,
    DateTimeOffset SentAt,
    DateTimeOffset ExpiresAt,
    string InvitedBy,
    BetaInviteStatus Status,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? UsedAt,
    string? WorkspaceSlug);

/// <param name="Items">This page, newest first.</param>
/// <param name="Total">Rows matching the filters.</param>
/// <param name="NextCursor">Pass as <c>cursor</c> for the next page; null on the last.</param>
public sealed record OperatorInvitePage(IReadOnlyList<OperatorInvite> Items, int Total, string? NextCursor);

/// <param name="EntryIds">Confirmed waitlist entries to invite; ones already invited or not confirmed are skipped.</param>
/// <param name="Email">Or one address, on the waitlist or not (someone met in person).</param>
/// <param name="Language">The email's language for a direct invite: <c>en</c> or <c>da</c>. Entries use their own.</param>
/// <param name="Note">For the log, e.g. "Batch 4: Jira teams with agents".</param>
public sealed record CreateBetaInvitesRequest(
    [MaxLength(200)] Guid[]? EntryIds = null,
    [EmailAddress, StringLength(BetaConfiguration.EmailLength)] string? Email = null,
    [AllowedValues("en", "da", null)] string? Language = null,
    [StringLength(BetaConfiguration.NoteLength)] string? Note = null) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if ((EntryIds is { Length: > 0 }) == (Email is not null))
        {
            yield return new ValidationResult("Invite waitlist entries or one email, not both.", [nameof(EntryIds), nameof(Email)]);
        }
    }
}

/// <param name="Sent">The invites sent.</param>
/// <param name="Skipped">Entries left out: not confirmed, already invited or in the beta, or not found.</param>
public sealed record BetaInvitesSent(IReadOnlyList<OperatorInvite> Sent, int Skipped);

/// <param name="Id">Action id.</param>
/// <param name="At">When.</param>
/// <param name="Operator">Who: the operator's name.</param>
/// <param name="Kind">What: invite, resendInvite or voidInvite.</param>
/// <param name="Email">The invite's address; null once the person removed themselves.</param>
/// <param name="WorkspaceSlug">The workspace acted on, if any.</param>
/// <param name="Note">The operator's note.</param>
public sealed record OperatorLogEntry(
    Guid Id, DateTimeOffset At, string Operator, OperatorActionKind Kind, string? Email, string? WorkspaceSlug, string? Note);

/// <param name="Items">This page, newest first.</param>
/// <param name="Total">Every action.</param>
/// <param name="NextCursor">Pass as <c>cursor</c> for the next page; null on the last.</param>
public sealed record OperatorLogPage(IReadOnlyList<OperatorLogEntry> Items, int Total, string? NextCursor);

/// <summary>Filters for the waitlist view.</summary>
public sealed record WaitlistQuery(
    WaitlistStatus? Status, TeamSize? TeamSize, CurrentTool? CurrentTool, AiAgentUse? AiAgents, string? Language, string? Search);

public enum OperatorChangeResult
{
    Ok,
    NotFound,

    /// <summary>A live or accepted invite already exists for the address.</summary>
    AlreadyInvited,

    /// <summary>Only an invite not opened yet can be re-sent.</summary>
    NotPending,

    /// <summary>A workspace was created with it.</summary>
    Used,
}

/// <summary>
/// The operator backoffice (task 040, ADR-013 "Operator"): every workspace's counts, the waitlist and beta invites.
/// Counts and metadata only: no issue, comment, file or meeting content ever leaves here. Every write leaves an
/// <see cref="OperatorAction"/>.
/// </summary>
/// <remarks>
/// Reads span every tenant by design, so tenant-owned tables are queried with <c>IgnoreQueryFilters([TenantFilter])</c>
/// (ADR-009); only <c>/api/v1/operator/*</c>, behind <see cref="OperatorAttribute"/>, and the operator MCP tool call it.
/// </remarks>
public sealed partial class OperatorService(
    IDbContextFactory<KuproDbContext> dbFactory,
    IEntitlements entitlements,
    EmailOutbox outbox,
    BetaMail mail,
    TimeProvider clock)
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    private static readonly OperatorActionKind[] VoiceReportKinds =
    [
        OperatorActionKind.ListVoiceReports, OperatorActionKind.OpenVoiceReport, OperatorActionKind.ListenVoiceReport,
        OperatorActionKind.UpdateVoiceReport, OperatorActionKind.DeleteVoiceReport,
    ];

    public async Task<OperatorWorkspacePage> ListWorkspacesAsync(string? search, int? limit, string? cursor, CancellationToken ct)
    {
        var (offset, take) = Page(limit, cursor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var workspaces = db.Workspaces.AsNoTracking();
        if (Pattern(search) is { } like)
        {
            // Operator reads span tenants (see remarks).
            var members = db.Members.IgnoreQueryFilters([KuproDbContext.TenantFilter]);
            workspaces = workspaces.Where(w => EF.Functions.ILike(w.Name, like, "\\") || EF.Functions.ILike(w.Slug, like, "\\")
                || members.Any(m => m.WorkspaceId == w.Id && m.Kind == MemberKind.Human && m.Role == WorkspaceRole.Owner
                                    && m.Status == MemberStatus.Active
                                    && db.Users.Any(u => u.Id == m.UserId && EF.Functions.ILike(u.Email, like, "\\"))));
        }

        var total = await workspaces.CountAsync(ct);
        var ids = await workspaces.OrderByDescending(w => w.CreatedAt).ThenBy(w => w.Id).Skip(offset).Take(take)
            .Select(w => w.Id).ToListAsync(ct);
        var rows = await RowsAsync(db, ids, ct);
        return new OperatorWorkspacePage([.. ids.Select(id => rows[id])], total, Next(offset, take, total));
    }

    public async Task<OperatorWorkspaceDetail?> GetWorkspaceAsync(string slug, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var id = await db.Workspaces.Where(w => w.Slug == slug).Select(w => (Guid?)w.Id).SingleOrDefaultAsync(ct);
        if (id is null)
        {
            return null;
        }

        var row = (await RowsAsync(db, [id.Value], ct))[id.Value];
        var invite = await InviteRows(db, db.BetaInvites.Where(i => i.CreatedWorkspaceId == id)).FirstOrDefaultAsync(ct);
        var actions = await LogRows(db, db.OperatorActions.Where(a => a.TargetWorkspaceId == id)).Take(MaxLimit).ToListAsync(ct);
        return new OperatorWorkspaceDetail(row, invite is null ? null : ToInvite(invite, clock.GetUtcNow()), actions);
    }

    /// <summary>
    /// The waitlist plus the people who came in through it: an accepted entry lives on as its invite record. Filtered
    /// and paged in memory: the list stays small, since unconfirmed entries go after 7 days and the rest after 12 months.
    /// </summary>
    public async Task<OperatorWaitlistPage> ListWaitlistAsync(WaitlistQuery query, int? limit, string? cursor, CancellationToken ct)
    {
        var (offset, take) = Page(limit, cursor);
        var now = clock.GetUtcNow();
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var entries = await db.WaitlistEntries.AsNoTracking()
            .Select(e => new
            {
                e.Id,
                e.Email,
                e.Language,
                e.TeamSize,
                e.CurrentTool,
                e.AiAgents,
                e.SwitchReason,
                e.CreatedAt,
                e.ConfirmedAt,
                Invite = db.BetaInvites.Where(i => i.EntryId == e.Id && i.VoidedAt == null && i.BoundUserId == null && i.ExpiresAt > now)
                    .OrderByDescending(i => i.SentAt).Select(i => new { i.Id, i.SentAt }).FirstOrDefault(),
            })
            .ToListAsync(ct);
        var accepted = await db.BetaInvites.AsNoTracking()
            .Where(i => i.JoinedWaitlistAt != null && i.BoundUserId != null)
            .Select(i => new OperatorWaitlistRow(null, i.Id, i.Email, i.Language, i.TeamSize, i.CurrentTool, i.AiAgents,
                i.SwitchReason, i.JoinedWaitlistAt, null, i.SentAt, i.BoundAt, WaitlistStatus.Accepted))
            .ToListAsync(ct);

        var all = entries
            .Select(e => new OperatorWaitlistRow(e.Id, e.Invite?.Id, e.Email, e.Language, e.TeamSize, e.CurrentTool, e.AiAgents,
                e.SwitchReason, e.CreatedAt, e.ConfirmedAt, e.Invite?.SentAt, null,
                e.ConfirmedAt is null ? WaitlistStatus.Unconfirmed : e.Invite is not null ? WaitlistStatus.Invited : WaitlistStatus.Waiting))
            .Concat(accepted)
            .ToList();
        var counts = new WaitlistCounts(
            all.Count(r => r.Status == WaitlistStatus.Unconfirmed), all.Count(r => r.Status == WaitlistStatus.Waiting),
            all.Count(r => r.Status == WaitlistStatus.Invited), all.Count(r => r.Status == WaitlistStatus.Accepted));

        var search = query.Search?.Trim();
        var matching = all
            .Where(r => query.Status is null || r.Status == query.Status)
            .Where(r => query.TeamSize is null || r.TeamSize == query.TeamSize)
            .Where(r => query.CurrentTool is null || r.CurrentTool == query.CurrentTool)
            .Where(r => query.AiAgents is null || r.AiAgents == query.AiAgents)
            .Where(r => query.Language is null || r.Language == query.Language)
            .Where(r => string.IsNullOrEmpty(search) || r.Email.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.JoinedAt).ThenBy(r => r.Email, StringComparer.Ordinal)
            .ToList();
        return new OperatorWaitlistPage([.. matching.Skip(offset).Take(take)], matching.Count, Next(offset, take, matching.Count), counts);
    }

    public async Task<OperatorInvitePage> ListInvitesAsync(BetaInviteStatus? status, string? search, int? limit, string? cursor, CancellationToken ct)
    {
        var (offset, take) = Page(limit, cursor);
        var now = clock.GetUtcNow();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var invites = db.BetaInvites.AsNoTracking();
        invites = status switch
        {
            BetaInviteStatus.Voided => invites.Where(i => i.VoidedAt != null),
            BetaInviteStatus.Used => invites.Where(i => i.VoidedAt == null && i.UsedAt != null),
            BetaInviteStatus.Accepted => invites.Where(i => i.VoidedAt == null && i.UsedAt == null && i.BoundUserId != null),
            BetaInviteStatus.Pending => invites.Where(i => i.VoidedAt == null && i.BoundUserId == null && i.ExpiresAt > now),
            BetaInviteStatus.Expired => invites.Where(i => i.VoidedAt == null && i.BoundUserId == null && i.ExpiresAt <= now),
            _ => invites,
        };
        if (Pattern(search) is { } like)
        {
            invites = invites.Where(i => EF.Functions.ILike(i.Email, like, "\\"));
        }

        var total = await invites.CountAsync(ct);
        var rows = await InviteRows(db, invites).Skip(offset).Take(take).ToListAsync(ct);
        return new OperatorInvitePage([.. rows.Select(r => ToInvite(r, now))], total, Next(offset, take, total));
    }

    /// <param name="voiceReports">
    /// False for an operator's agent: what was done with which voice report is not counts, and MCP gets only counts
    /// (task 059 D5).
    /// </param>
    public async Task<OperatorLogPage> ListActionsAsync(int? limit, string? cursor, CancellationToken ct, bool voiceReports = true)
    {
        var (offset, take) = Page(limit, cursor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var actions = voiceReports ? db.OperatorActions : db.OperatorActions.Where(a => !VoiceReportKinds.Contains(a.Kind));
        var total = await actions.CountAsync(ct);
        var rows = await LogRows(db, actions).Skip(offset).Take(take).ToListAsync(ct);
        return new OperatorLogPage(rows, total, Next(offset, take, total));
    }

    /// <summary>
    /// Invites confirmed waitlist entries (skipping ones not confirmed, already invited or in the beta), or one email.
    /// Each invite emails a single-use link, valid 30 days, in the entry's language.
    /// </summary>
    public async Task<(OperatorChangeResult Result, BetaInvitesSent? Sent)> InviteAsync(
        Guid operatorId, CreateBetaInvitesRequest request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var created = new List<(BetaInvite Invite, string Token)>();
        List<OutboxMessage> emails;
        var skipped = 0;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            if (request.EntryIds is { Length: > 0 } ids)
            {
                var distinct = ids.Distinct().ToList();
                var entries = await db.WaitlistEntries
                    .Where(e => distinct.Contains(e.Id) && e.ConfirmedAt != null)
                    .Where(e => !db.BetaInvites.Any(i => (i.EntryId == e.Id || i.Email == e.Email)
                        && (i.BoundUserId != null || (i.VoidedAt == null && i.ExpiresAt > now))))
                    .ToListAsync(ct);
                skipped = distinct.Count - entries.Count;
                created.AddRange(entries.Select(e => NewInvite(db, operatorId, e.Email, e.Language, e.Id, request.Note, now)));
            }
            else
            {
                var address = request.Email!.Trim().ToLowerInvariant();
                if (await db.BetaInvites.AnyAsync(i => i.Email == address
                        && (i.BoundUserId != null || (i.VoidedAt == null && i.ExpiresAt > now)), ct))
                {
                    return (OperatorChangeResult.AlreadyInvited, null);
                }

                var entry = await db.WaitlistEntries.Where(e => e.Email == address)
                    .Select(e => new { e.Id, e.Language }).SingleOrDefaultAsync(ct);
                created.Add(NewInvite(db, operatorId, address, request.Language ?? entry?.Language ?? "en", entry?.Id, request.Note, now));
            }

            // Saved with the invites: an invite exists only with its email queued (ADR-025).
            emails = [.. created.Select(c => outbox.Add(db, mail.Invite(c.Invite.Email, c.Invite.Language, c.Token), EmailKinds.BetaInvite))];
            await db.SaveChangesAsync(ct);
        }

        await outbox.SendAsync(emails);

        var sent = await InvitesAsync([.. created.Select(c => c.Invite.Id)], ct);
        return (OperatorChangeResult.Ok, new BetaInvitesSent(sent, skipped));
    }

    /// <summary>A new link for an invite not opened yet (expired ones included); the old link stops working.</summary>
    public async Task<(OperatorChangeResult Result, OperatorInvite? Invite)> ResendAsync(Guid operatorId, Guid inviteId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        BetaInvite? invite;
        OutboxMessage email;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            invite = await db.BetaInvites.SingleOrDefaultAsync(i => i.Id == inviteId, ct);
            if (invite is null)
            {
                return (OperatorChangeResult.NotFound, null);
            }

            if (invite.BoundUserId is not null || invite.VoidedAt is not null)
            {
                return (OperatorChangeResult.NotPending, null);
            }

            var token = BetaTokens.New();
            invite.TokenHash = BetaTokens.Hash(token);
            invite.SentAt = now;
            invite.ExpiresAt = now.AddDays(BetaMail.InviteDays);
            db.OperatorActions.Add(Action(operatorId, OperatorActionKind.ResendInvite, invite, null, now));
            email = outbox.Add(db, mail.Invite(invite.Email, invite.Language, token), EmailKinds.BetaInvite);
            await db.SaveChangesAsync(ct);
        }

        await outbox.SendAsync([email]);
        return (OperatorChangeResult.Ok, (await InvitesAsync([invite.Id], ct)).Single());
    }

    /// <summary>Voids an invite no workspace was created with, opened or not. Voiding twice is fine.</summary>
    public async Task<OperatorChangeResult> VoidAsync(Guid operatorId, Guid inviteId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var invite = await db.BetaInvites.SingleOrDefaultAsync(i => i.Id == inviteId, ct);
        if (invite is null)
        {
            return OperatorChangeResult.NotFound;
        }

        if (invite.UsedAt is not null)
        {
            return OperatorChangeResult.Used;
        }

        if (invite.VoidedAt is null)
        {
            var now = clock.GetUtcNow();
            invite.VoidedAt = now;
            db.OperatorActions.Add(Action(operatorId, OperatorActionKind.VoidInvite, invite, null, now));
            await db.SaveChangesAsync(ct);
        }

        return OperatorChangeResult.Ok;
    }

    private static (BetaInvite Invite, string Token) NewInvite(
        KuproDbContext db, Guid operatorId, string address, string language, Guid? entryId, string? note, DateTimeOffset now)
    {
        var token = BetaTokens.New();
        var invite = new BetaInvite
        {
            Id = Guid.CreateVersion7(),
            Email = address,
            Language = language,
            EntryId = entryId,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            TokenHash = BetaTokens.Hash(token),
            CreatedAt = now,
            SentAt = now,
            ExpiresAt = now.AddDays(BetaMail.InviteDays),
            InvitedById = operatorId,
        };
        db.BetaInvites.Add(invite);
        db.OperatorActions.Add(Action(operatorId, OperatorActionKind.Invite, invite, invite.Note, now));
        return (invite, token);
    }

    private static OperatorAction Action(Guid operatorId, OperatorActionKind kind, BetaInvite invite, string? note, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(),
        OperatorId = operatorId,
        Kind = kind,
        InviteId = invite.Id,
        EntryId = invite.EntryId,
        TargetWorkspaceId = invite.CreatedWorkspaceId,
        Note = note,
        At = now,
    };

    private async Task<IReadOnlyList<OperatorInvite>> InvitesAsync(IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await InviteRows(db, db.BetaInvites.Where(i => ids.Contains(i.Id))).ToListAsync(ct);
        return [.. rows.Select(r => ToInvite(r, now))];
    }

    /// <summary>Counts per workspace, one round trip for a page of ids.</summary>
    private async Task<Dictionary<Guid, OperatorWorkspace>> RowsAsync(KuproDbContext db, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var period = MeetingBudget.Period(clock.GetUtcNow());
        // Operator reads span tenants (see remarks).
        var members = db.Members.IgnoreQueryFilters([KuproDbContext.TenantFilter]);
        var usage = db.MeetingUsage.IgnoreQueryFilters([KuproDbContext.TenantFilter]);
        var connections = db.AiConnections.IgnoreQueryFilters([KuproDbContext.TenantFilter]);
        var issues = db.Issues.IgnoreQueryFilters([KuproDbContext.TenantFilter]);
        var rows = await db.Workspaces.AsNoTracking()
            .Where(w => ids.Contains(w.Id))
            .Select(w => new
            {
                w.Id,
                w.Name,
                w.Slug,
                w.CreatedAt,
                Owners = members
                    .Where(m => m.WorkspaceId == w.Id && m.Kind == MemberKind.Human && m.Role == WorkspaceRole.Owner && m.Status == MemberStatus.Active)
                    .Join(db.Users, m => m.UserId, u => u.Id, (m, u) => u.Email)
                    .OrderBy(e => e)
                    .ToList(),
                Seats = members.Where(m => m.WorkspaceId == w.Id).Count(WorkspaceService.IsSeat),
                Guests = members.Count(m => m.WorkspaceId == w.Id && m.Kind == MemberKind.Human && m.Role == WorkspaceRole.Guest
                                            && (m.Status == MemberStatus.Active || m.Status == MemberStatus.Invited)),
                Agents = members.Where(m => m.WorkspaceId == w.Id).Count(WorkspaceService.IsActiveAgent),
                BetaSince = db.BetaInvites.Where(i => i.CreatedWorkspaceId == w.Id).Min(i => i.UsedAt),
                AiCents = usage
                    .Where(u => u.WorkspaceId == w.Id && u.Period == period && u.PaidBy == AiPaidBy.Kupro)
                    .Sum(u => (decimal?)u.CostCents),
                OwnAiKey = connections.Any(c => c.WorkspaceId == w.Id),
                LastActivity = issues
                    .Where(i => i.WorkspaceId == w.Id).Max(i => (DateTimeOffset?)i.UpdatedAt),
            })
            .AsSplitQuery()
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.Id, r => new OperatorWorkspace(r.Id, r.Name, r.Slug, r.CreatedAt, r.Owners, r.Seats, r.Guests,
            r.Agents, r.Seats * entitlements.AgentsPerSeat, r.BetaSince, Math.Round((r.AiCents ?? 0) / 100, 2), r.OwnAiKey, r.LastActivity));
    }

    private sealed record InviteRow(
        Guid Id, string Email, string Language, string? Note, bool FromWaitlist, DateTimeOffset SentAt, DateTimeOffset ExpiresAt,
        string InvitedBy, DateTimeOffset? VoidedAt, DateTimeOffset? BoundAt, DateTimeOffset? UsedAt, string? WorkspaceSlug);

    private static IQueryable<InviteRow> InviteRows(KuproDbContext db, IQueryable<BetaInvite> invites) =>
        invites.OrderByDescending(i => i.SentAt).ThenBy(i => i.Id)
            .Select(i => new InviteRow(
                i.Id, i.Email, i.Language, i.Note, i.EntryId != null || i.JoinedWaitlistAt != null, i.SentAt, i.ExpiresAt,
                db.Users.Where(u => u.Id == i.InvitedById).Select(u => u.DisplayName).First(),
                i.VoidedAt, i.BoundAt, i.UsedAt,
                db.Workspaces.Where(w => w.Id == i.CreatedWorkspaceId).Select(w => w.Slug).FirstOrDefault()));

    private static OperatorInvite ToInvite(InviteRow r, DateTimeOffset now) => new(
        r.Id, r.Email, r.Language, r.Note, r.FromWaitlist, r.SentAt, r.ExpiresAt, r.InvitedBy,
        r.VoidedAt is not null ? BetaInviteStatus.Voided
        : r.UsedAt is not null ? BetaInviteStatus.Used
        : r.BoundAt is not null ? BetaInviteStatus.Accepted
        : r.ExpiresAt <= now ? BetaInviteStatus.Expired
        : BetaInviteStatus.Pending,
        r.BoundAt, r.UsedAt, r.WorkspaceSlug);

    private static IQueryable<OperatorLogEntry> LogRows(KuproDbContext db, IQueryable<OperatorAction> actions) =>
        actions.OrderByDescending(a => a.At).ThenByDescending(a => a.Id)
            .Select(a => new OperatorLogEntry(
                a.Id, a.At,
                db.Users.Where(u => u.Id == a.OperatorId).Select(u => u.DisplayName).First(),
                a.Kind,
                db.BetaInvites.Where(i => i.Id == a.InviteId).Select(i => i.Email).FirstOrDefault(),
                db.Workspaces.Where(w => w.Id == a.TargetWorkspaceId).Select(w => w.Slug).FirstOrDefault(),
                a.Note));

    /// <summary>Offset paging: operator lists are small and read by one person at a time.</summary>
    internal static (int Offset, int Take) Page(int? limit, string? cursor) =>
        (int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) ? offset : 0,
            Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit));

    internal static string? Next(int offset, int take, int total) =>
        offset + take < total ? (offset + take).ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>An ILIKE pattern for "contains", with the wildcards in the search escaped; null for an empty search.</summary>
    private static string? Pattern(string? search) =>
        string.IsNullOrWhiteSpace(search)
            ? null
            : "%" + search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

}
