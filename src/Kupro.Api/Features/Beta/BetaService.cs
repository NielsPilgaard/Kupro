using System.ComponentModel.DataAnnotations;
using Kupro.Api.Data;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Outbox;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Kupro.Api.Features.Beta;

/// <param name="Email">Where to send the confirmation link.</param>
/// <param name="Language">The page's language, <c>en</c> or <c>da</c>; every email to them uses it.</param>
/// <param name="Consent">The consent box was ticked. Required.</param>
/// <param name="ConsentText">The consent text as shown next to the box; stored with the time.</param>
/// <param name="TeamSize">Optional: how many people would use Kupro.</param>
/// <param name="CurrentTool">Optional: the tracker used today.</param>
/// <param name="AiAgents">Optional: whether the team uses AI coding agents.</param>
/// <param name="SwitchReason">Optional: what would make them switch, up to 500 characters.</param>
/// <param name="Website">Leave empty: a field people never see, so a filled one marks a bot.</param>
public sealed record JoinWaitlistRequest(
    [Required, EmailAddress, StringLength(BetaConfiguration.EmailLength)] string Email,
    [Required, AllowedValues("en", "da")] string Language,
    bool Consent,
    [Required, StringLength(BetaConfiguration.ConsentLength, MinimumLength = 1)] string ConsentText,
    TeamSize? TeamSize = null,
    CurrentTool? CurrentTool = null,
    AiAgentUse? AiAgents = null,
    [StringLength(BetaConfiguration.SwitchReasonLength)] string? SwitchReason = null,
    [StringLength(200)] string? Website = null) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!Consent)
        {
            yield return new ValidationResult("Tick the consent box so Kupro may keep your email.", [nameof(Consent)]);
        }
    }
}

/// <param name="Received">Always true: the answer is the same whether the email is new, listed or invited.</param>
public sealed record WaitlistReceived(bool Received);

/// <param name="Token">The token from the email's link.</param>
public sealed record WaitlistLinkRequest([Required, StringLength(400)] string Token);

/// <param name="Confirmed">True: the entry is on the list.</param>
/// <param name="Language">The entry's language, for the page to answer in.</param>
public sealed record WaitlistConfirmed(bool Confirmed, string Language);

/// <param name="Language">The app's language, <c>en</c> or <c>da</c>, for the confirmation email if one is needed.</param>
/// <param name="ConsentText">The text next to the button, stored as the consent.</param>
public sealed record JoinWaitlistSignedInRequest(
    [Required, AllowedValues("en", "da")] string Language,
    [Required, StringLength(BetaConfiguration.ConsentLength, MinimumLength = 1)] string ConsentText);

/// <param name="InviteOnly">Hosted Kupro's private beta: creating a workspace needs an invite.</param>
/// <param name="CanCreateWorkspace">You may create a workspace now: no gate, or you hold an unused invite.</param>
/// <param name="OnWaitlist">Your account email is on the waitlist.</param>
/// <param name="WaitlistConfirmed">That entry is confirmed; false means a confirmation email is waiting in your inbox.</param>
public sealed record BetaStatus(bool InviteOnly, bool CanCreateWorkspace, bool OnWaitlist, bool WaitlistConfirmed);

/// <summary>
/// The private beta's waitlist and the person's side of invites (task 040, ADR-013 "Private beta"). The operator's
/// side lives in <see cref="Operators.OperatorService"/>.
/// </summary>
public sealed partial class BetaService(
    IDbContextFactory<KuproDbContext> dbFactory,
    IEntitlements entitlements,
    EmailOutbox outbox,
    BetaMail mail,
    TimeProvider clock)
{
    /// <summary>Unconfirmed entries are deleted after this.</summary>
    public static readonly TimeSpan ConfirmWindow = TimeSpan.FromDays(7);

    /// <summary>A repeat sign-up re-sends the confirmation at most this often, so the form can't flood an inbox.</summary>
    public static readonly TimeSpan ResendAfter = TimeSpan.FromMinutes(10);

    /// <summary>Confirmed entries never invited are deleted this long after confirming.</summary>
    public const int KeepMonths = 12;

    /// <summary>
    /// Adds or refreshes an entry and sends the confirmation. Says nothing about what was there: a confirmed entry is
    /// left as it is, since anyone can post any address; an unconfirmed one takes the new answers.
    /// </summary>
    public async Task JoinAsync(JoinWaitlistRequest request, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(request.Website))
        {
            return; // The honeypot: answered like any other request, and dropped.
        }

        var address = request.Email.Trim().ToLowerInvariant();
        var now = clock.GetUtcNow();
        OutboxMessage? email;

        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            if (await HasInviteAsync(db, address, ct))
            {
                return;
            }

            var entry = await db.WaitlistEntries.SingleOrDefaultAsync(e => e.Email == address, ct);
            if (entry?.ConfirmedAt is not null)
            {
                return;
            }

            if (entry is null)
            {
                entry = new WaitlistEntry
                {
                    Id = Guid.CreateVersion7(),
                    Email = address,
                    Language = request.Language,
                    ConsentText = request.ConsentText.Trim(),
                    ConsentAt = now,
                    CreatedAt = now,
                };
                db.WaitlistEntries.Add(entry);
            }

            entry.Language = request.Language;
            entry.ConsentText = request.ConsentText.Trim();
            entry.ConsentAt = now;
            entry.TeamSize = request.TeamSize ?? entry.TeamSize;
            entry.CurrentTool = request.CurrentTool ?? entry.CurrentTool;
            entry.AiAgents = request.AiAgents ?? entry.AiAgents;
            entry.SwitchReason = Trimmed(request.SwitchReason) ?? entry.SwitchReason;
            var token = entry.ConfirmSentAt is { } sent && now - sent < ResendAfter ? null : NewConfirmation(entry, now);
            if (token is not null && db.Entry(entry).State != EntityState.Added)
            {
                await DropOldConfirmationAsync(db, entry.Email, ct);
            }

            email = token is null ? null : outbox.Add(db, mail.Confirm(entry.Email, entry.Language, token), EmailKinds.WaitlistConfirm);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return; // The same address in two requests at once: the other one sends the email.
            }
        }

        if (email is not null)
        {
            await outbox.SendAsync([email]);
        }
    }

    /// <summary>Confirms the entry behind a confirmation link. Null when the link is unknown, used or too old.</summary>
    public async Task<WaitlistConfirmed?> ConfirmAsync(string token, CancellationToken ct)
    {
        var hash = BetaTokens.Hash(token);
        var now = clock.GetUtcNow();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var entry = await db.WaitlistEntries.SingleOrDefaultAsync(e => e.ConfirmTokenHash == hash && e.ConfirmedAt == null, ct);
        if (entry is null || now - entry.CreatedAt > ConfirmWindow)
        {
            return null;
        }

        entry.ConfirmedAt = now;
        entry.ConfirmTokenHash = null;
        await db.SaveChangesAsync(ct);
        return new WaitlistConfirmed(true, entry.Language);
    }

    /// <summary>
    /// The removal link in every waitlist and invite email: deletes the entry and any invite not used yet for that
    /// address, at once. False when the token isn't one of ours.
    /// </summary>
    public async Task<bool> RemoveAsync(string token, CancellationToken ct)
    {
        if (mail.RemovalEmail(token) is not { } address)
        {
            return false;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.BetaInvites.Where(i => i.Email == address && i.UsedAt == null).ExecuteDeleteAsync(ct);
            await db.WaitlistEntries.Where(e => e.Email == address).ExecuteDeleteAsync(ct);
            // Removed means no more waitlist or invite mail, including what the outbox still holds.
            await EmailOutbox.DropAsync(db, address, [EmailKinds.WaitlistConfirm, EmailKinds.BetaInvite], ct);
            await tx.CommitAsync(ct);
        });
        return true;
    }

    /// <summary>What the create-workspace screen shows a signed-in person.</summary>
    public async Task<BetaStatus> StatusAsync(Guid userId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var address = await db.Users.Where(u => u.Id == userId).Select(u => u.Email).SingleAsync(ct);
        var entry = await db.WaitlistEntries.AsNoTracking().Where(e => e.Email == address)
            .Select(e => new { e.ConfirmedAt }).SingleOrDefaultAsync(ct);
        return new BetaStatus(entitlements.WorkspacesNeedInvite, await entitlements.CanCreateWorkspaceAsync(userId, ct),
            entry is not null, entry?.ConfirmedAt is not null);
    }

    /// <summary>
    /// "Join the waitlist" for a signed-in person with no invite: their account email, confirmed at once when Keycloak
    /// verified it, otherwise by the usual email.
    /// </summary>
    public async Task<BetaStatus> JoinSignedInAsync(Guid userId, JoinWaitlistSignedInRequest request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        OutboxMessage? email = null;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var user = await db.Users.Where(u => u.Id == userId).Select(u => new { u.Email, u.EmailVerified }).SingleAsync(ct);
            var entry = await db.WaitlistEntries.SingleOrDefaultAsync(e => e.Email == user.Email, ct);
            if (entry is null)
            {
                entry = new WaitlistEntry
                {
                    Id = Guid.CreateVersion7(),
                    Email = user.Email,
                    Language = request.Language,
                    ConsentText = request.ConsentText.Trim(),
                    ConsentAt = now,
                    CreatedAt = now,
                };
                db.WaitlistEntries.Add(entry);
            }

            if (entry.ConfirmedAt is null)
            {
                if (user.EmailVerified)
                {
                    entry.ConfirmedAt = now;
                    entry.ConfirmTokenHash = null;
                }
                else if (entry.ConfirmSentAt is not { } sent || now - sent >= ResendAfter)
                {
                    if (db.Entry(entry).State != EntityState.Added)
                    {
                        await DropOldConfirmationAsync(db, entry.Email, ct);
                    }

                    email = outbox.Add(db, mail.Confirm(entry.Email, entry.Language, NewConfirmation(entry, now)), EmailKinds.WaitlistConfirm);
                }
            }

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // A double click: the first request added the entry.
                return await StatusAsync(userId, ct);
            }
        }

        if (email is not null)
        {
            await outbox.SendAsync([email]);
        }

        return await StatusAsync(userId, ct);
    }

    /// <summary>
    /// Binds the invite behind a link to the signed-in user, whatever email they signed up with. Opening it again is
    /// fine; another user, a voided link or one past 30 days gets null. The waitlist answers move to the invite and
    /// the entry is removed.
    /// </summary>
    public async Task<BetaStatus?> ClaimInviteAsync(Guid userId, string token, CancellationToken ct)
    {
        var hash = BetaTokens.Hash(token);
        var now = clock.GetUtcNow();
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var invite = await db.BetaInvites.SingleOrDefaultAsync(i => i.TokenHash == hash && i.VoidedAt == null, ct);
            if (invite is null || (invite.BoundUserId is { } bound && bound != userId)
                || (invite.BoundUserId is null && invite.ExpiresAt <= now))
            {
                return null;
            }

            if (invite.BoundUserId is null)
            {
                invite.BoundUserId = userId;
                invite.BoundAt = now;
                if (invite.EntryId is { } entryId && await db.WaitlistEntries.SingleOrDefaultAsync(e => e.Id == entryId, ct) is { } entry)
                {
                    invite.JoinedWaitlistAt = entry.CreatedAt;
                    invite.TeamSize = entry.TeamSize;
                    invite.CurrentTool = entry.CurrentTool;
                    invite.AiAgents = entry.AiAgents;
                    invite.SwitchReason = entry.SwitchReason;
                    db.WaitlistEntries.Remove(entry);
                }

                await db.SaveChangesAsync(ct);
            }
        }

        return await StatusAsync(userId, ct);
    }

    /// <summary>
    /// Retention (privacy policy): unconfirmed entries after 7 days; confirmed ones 12 months after confirming, unless
    /// an invite to them is live or was accepted (an accepted one has already moved to its invite).
    /// </summary>
    public static async Task<int> PurgeAsync(KuproDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var unconfirmed = now - ConfirmWindow;
        var stale = now.AddMonths(-KeepMonths);
        return await db.WaitlistEntries
            .Where(e => (e.ConfirmedAt == null && e.CreatedAt < unconfirmed)
                        || (e.ConfirmedAt < stale && !db.BetaInvites.Any(i => i.EntryId == e.Id
                            && (i.BoundUserId != null || (i.VoidedAt == null && i.ExpiresAt > now)))))
            .ExecuteDeleteAsync(ct);
    }

    /// <summary>An invite for the address is live or was taken: a new sign-up would only list them twice.</summary>
    private Task<bool> HasInviteAsync(KuproDbContext db, string address, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return db.BetaInvites.AnyAsync(i => i.Email == address
            && (i.BoundUserId != null || (i.VoidedAt == null && i.ExpiresAt > now)), ct);
    }

    /// <summary>A new confirmation link replaces the old one: an old email still in the outbox would carry a dead link.</summary>
    private static Task DropOldConfirmationAsync(KuproDbContext db, string address, CancellationToken ct) =>
        EmailOutbox.DropAsync(db, address, [EmailKinds.WaitlistConfirm], ct);

    private static string NewConfirmation(WaitlistEntry entry, DateTimeOffset now)
    {
        var token = BetaTokens.New();
        entry.ConfirmTokenHash = BetaTokens.Hash(token);
        entry.ConfirmSentAt = now;
        return token;
    }

    private static string? Trimmed(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
