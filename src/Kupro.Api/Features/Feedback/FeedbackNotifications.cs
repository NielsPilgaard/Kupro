using System.Net.Mail;
using System.Text.RegularExpressions;
using Kupro.Api.Data;
using Kupro.Api.Features.Beta;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Issues;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Feedback;

/// <summary>What a notification names the site and its workspace by.</summary>
/// <param name="Site">The host, e.g. <c>shop.example.com</c>.</param>
public sealed record FeedbackNotifySite(string Site, string Workspace);

/// <param name="Reference">The issue key.</param>
/// <param name="Quote">The first line, redacted and without links.</param>
public sealed record FeedbackNotifyItem(string Reference, string? Quote);

/// <summary>Sends a site's notifications on one channel. Email now; another channel is another sender.</summary>
public interface IFeedbackNotifySender
{
    FeedbackNotifyChannel Channel { get; }

    /// <summary>Each stages its message in <paramref name="db"/>; the caller saves and commits.</summary>
    void Confirm(KuproDbContext db, FeedbackNotifyTarget target, FeedbackNotifySite site, string owner, string token);

    void Report(KuproDbContext db, FeedbackNotifyTarget target, FeedbackNotifySite site, FeedbackNotifyItem report, string link);

    void Batch(KuproDbContext db, FeedbackNotifyTarget target, FeedbackNotifySite site, bool daily, IReadOnlyList<FeedbackNotifyItem> reports, int total, string link);
}

/// <summary>Through the outbox (ADR-025), sent on its next pass.</summary>
public sealed class FeedbackEmailSender(FeedbackMail mail, EmailOutbox outbox, TimeProvider clock) : IFeedbackNotifySender
{
    public FeedbackNotifyChannel Channel => FeedbackNotifyChannel.Email;

    public void Confirm(KuproDbContext db, FeedbackNotifyTarget target, FeedbackNotifySite site, string owner, string token) =>
        Stage(db, target, mail.NotifyConfirm(target, site, owner, token), EmailKinds.FeedbackNotifyConfirm);

    public void Report(KuproDbContext db, FeedbackNotifyTarget target, FeedbackNotifySite site, FeedbackNotifyItem report, string link) =>
        Stage(db, target, mail.NotifyReport(target, site, report, link), EmailKinds.FeedbackNotify);

    public void Batch(KuproDbContext db, FeedbackNotifyTarget target, FeedbackNotifySite site, bool daily, IReadOnlyList<FeedbackNotifyItem> reports, int total, string link) =>
        Stage(db, target, mail.NotifyBatch(target, site, daily, reports, total, link), EmailKinds.FeedbackNotify);

    private void Stage(KuproDbContext db, FeedbackNotifyTarget target, EmailMessage message, string kind)
    {
        var row = outbox.Add(db, message, kind);
        row.NextAttemptAt = clock.GetUtcNow();
        row.AboutId = target.Id;
    }
}

/// <summary>
/// Who hears about a site's new reports (task 079): the list an Owner keeps per feedback key, its confirmations and
/// stops, and the messages themselves. Owns FeedbackNotifyTarget. Nothing but a confirmation goes to an address until
/// someone there confirms it, as an Owner can type any address.
/// </summary>
public sealed partial class FeedbackNotifications(
    IDbContextFactory<KuproDbContext> dbFactory,
    WorkspaceContext workspace,
    FeedbackMail mail,
    IEnumerable<IFeedbackNotifySender> senders,
    TimeProvider clock)
{
    /// <summary>Starts every notification link, so the email pages know which list they act on.</summary>
    public const string TokenPrefix = "n.";

    /// <summary>One message a report up to this many in a clock hour; the rest of the hour come in one summary.</summary>
    public const int EachPerHour = 20;

    /// <summary>Reports a summary lists by name; it counts the rest.</summary>
    public const int ListedInBatch = 20;

    public const int MaxTargets = 20;

    /// <summary>08:00 in Copenhagen in winter, until an Owner picks a time.</summary>
    public static readonly TimeOnly DefaultDailyAtUtc = new(7, 0);

    public async Task<IssueResult<IReadOnlyList<FeedbackNotifyTargetResponse>>> ListAsync(Guid keyId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (!await db.FeedbackKeys.AnyAsync(k => k.Id == keyId, ct))
        {
            return KeyNotFound(keyId);
        }

        var now = clock.GetUtcNow();
        var targets = await db.FeedbackNotifyTargets.AsNoTracking().Where(t => t.KeyId == keyId && t.RemovedAt == null)
            .OrderBy(t => t.CreatedAt).ToListAsync(ct);
        return targets.Select(t => Response(t, now)).ToList();
    }

    /// <summary>
    /// Puts an address on the list. Your own verified Kupro address is on at once; any other gets a confirmation first.
    /// One taken off and added again comes back as it was, stopped or not.
    /// </summary>
    public async Task<IssueResult<FeedbackNotifyTargetResponse>> AddAsync(Guid keyId, AddFeedbackNotifyTargetRequest request, CancellationToken ct)
    {
        if (Normalize(request.Address) is not { } address)
        {
            return new IssueError("address_invalid", $"\"{request.Address}\" isn't an email address.");
        }

        return await LockedAsync(keyId, db => AddAsync(db, keyId, request.Channel, address, ct), ct);
    }

    private async Task<IssueResult<FeedbackNotifyTargetResponse>> AddAsync(
        KuproDbContext db, Guid keyId, FeedbackNotifyChannel channel, string address, CancellationToken ct)
    {
        var key = await db.FeedbackKeys.AsNoTracking().SingleOrDefaultAsync(k => k.Id == keyId, ct);
        if (key is null)
        {
            return KeyNotFound(keyId);
        }

        if (key.RevokedAt is not null)
        {
            return new IssueError("feedback_key_revoked", "This key is revoked. Create a new one.");
        }

        var targets = db.FeedbackNotifyTargets.Where(t => t.KeyId == keyId);
        var target = await targets.AsTracking().SingleOrDefaultAsync(t => t.Channel == channel && t.Address == address, ct);
        if (target is { RemovedAt: null })
        {
            return new IssueError("feedback_notify_exists", $"{address} is on the list already.");
        }

        if (await targets.CountAsync(t => t.RemovedAt == null, ct) >= MaxTargets)
        {
            return new IssueError("feedback_notify_full", $"A site notifies at most {MaxTargets} addresses. Remove one first.");
        }

        var adder = await AdderAsync(db, ct);
        var now = clock.GetUtcNow();
        if (target is null)
        {
            target = Target(key, channel, address, adder, now);
            db.FeedbackNotifyTargets.Add(target);
        }
        else
        {
            target.RemovedAt = null;
        }

        if (target.ConfirmedAt is null && adder.Verified && address == adder.Email)
        {
            target.ConfirmedAt = now;
        }

        if (Waiting(target) && CanAsk(target, now) is null && mail.CanLink)
        {
            await AskAsync(db, key, target, adder.Name, now, ct);
        }

        await db.SaveChangesAsync(ct);
        return Response(target, now);
    }

    public async Task<IssueError?> RemoveAsync(Guid keyId, Guid targetId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var target = await db.FeedbackNotifyTargets.AsTracking()
            .SingleOrDefaultAsync(t => t.Id == targetId && t.KeyId == keyId && t.RemovedAt == null, ct);
        if (target is null)
        {
            return TargetNotFound(targetId);
        }

        target.RemovedAt = clock.GetUtcNow();
        target.ConfirmTokenHash = null;
        await db.SaveChangesAsync(ct);
        await EmailOutbox.DropAboutAsync(db, targetId, ct);
        return null;
    }

    /// <summary>
    /// Sends a new confirmation: "Send again" to one that hasn't answered, "Ask again" to one that stopped. One a day and
    /// <see cref="FeedbackUpdates.MaxConfirms"/> ever per address and site.
    /// </summary>
    public Task<IssueResult<FeedbackNotifyTargetResponse>> ResendAsync(Guid keyId, Guid targetId, CancellationToken ct) =>
        LockedAsync(keyId, db => ResendAsync(db, keyId, targetId, ct), ct);

    private async Task<IssueResult<FeedbackNotifyTargetResponse>> ResendAsync(KuproDbContext db, Guid keyId, Guid targetId, CancellationToken ct)
    {
        var target = await db.FeedbackNotifyTargets.AsTracking()
            .SingleOrDefaultAsync(t => t.Id == targetId && t.KeyId == keyId && t.RemovedAt == null, ct);
        if (target is null)
        {
            return TargetNotFound(targetId);
        }

        var key = await db.FeedbackKeys.AsNoTracking().SingleAsync(k => k.Id == keyId, ct);
        var now = clock.GetUtcNow();
        if (key.RevokedAt is not null)
        {
            return new IssueError("feedback_key_revoked", "This key is revoked. Create a new one.");
        }

        if (!Waiting(target) && target.StoppedAt is null)
        {
            return new IssueError("feedback_notify_confirmed", $"{target.Address} has confirmed already.");
        }

        if (CanAsk(target, now) is { } limit)
        {
            return limit;
        }

        if (!mail.CanLink)
        {
            return new IssueError("feedback_notify_unavailable", "This server has no public address (Api:PublicUrl), so it sends no emails.");
        }

        await AskAsync(db, key, target, (await AdderAsync(db, ct)).Name, now, ct);
        await db.SaveChangesAsync(ct);
        return Response(target, now);
    }

    /// <summary>One change to a list at a time, so two at once can't pass its limits (addresses, confirmations) together.</summary>
    private async Task<T> LockedAsync<T>(Guid keyId, Func<KuproDbContext, Task<T>> change, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"feedback-notify:" + keyId}, 0))", ct);
            var result = await change(db);
            await tx.CommitAsync(ct);
            return result;
        });
    }

    /// <summary>
    /// A new key's list starts with the Owner who made it: confirmed when Kupro has verified their address, else they get
    /// a confirmation like anyone. Part of the key's transaction; the caller saves.
    /// </summary>
    public async Task AddCreatorAsync(KuproDbContext db, FeedbackKey key, CancellationToken ct)
    {
        var adder = await AdderAsync(db, ct);
        if (Normalize(adder.Email) is not { } address)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var target = Target(key, FeedbackNotifyChannel.Email, address, adder, now);
        db.FeedbackNotifyTargets.Add(target);
        if (adder.Verified)
        {
            target.ConfirmedAt = now;
        }
        else if (mail.CanLink)
        {
            await AskAsync(db, key, target, adder.Name, now, ct);
        }
    }

    /// <summary>
    /// A report came in: tells the site's confirmed addresses, or marks it for the hour's summary or the daily email.
    /// Part of the intake's transaction; the caller saves.
    /// </summary>
    /// <param name="reference">The issue's key.</param>
    /// <param name="title">The issue's title: the report's first line, redacted.</param>
    /// <param name="link">The web app's path to the issue.</param>
    public async Task ReportedAsync(
        KuproDbContext db, FeedbackKey key, FeedbackReport report, string reference, string title, string link, CancellationToken ct)
    {
        if (key.Notify == FeedbackNotify.Off || !mail.CanLink || report.Site is null)
        {
            return;
        }

        var targets = await Confirmed(db, key.Id).ToListAsync(ct);
        if (targets.Count == 0)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var hour = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);
        if (key.Notify == FeedbackNotify.Daily
            || await db.FeedbackReports.CountAsync(r => r.KeyId == key.Id && r.CreatedAt >= hour && r.Id != report.Id, ct) >= EachPerHour)
        {
            report.NotifyPending = true;
            report.NotifyQuote = Quote(title);
            return;
        }

        var site = new FeedbackNotifySite(report.Site, await WorkspaceNameAsync(db, ct));
        var item = new FeedbackNotifyItem(reference, Quote(title));
        foreach (var target in targets)
        {
            Sender(target).Report(db, target, site, item, mail.AppLink(link));
        }
    }

    /// <summary>Confirms the address behind a confirmation link. False when the link is unknown, replaced or too old.</summary>
    public async Task<bool> ConfirmAsync(string token, CancellationToken ct)
    {
        if (!token.StartsWith(TokenPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var hash = BetaTokens.Hash(token);
        var now = clock.GetUtcNow();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // The link alone finds the target and its workspace, so there is no tenant to filter by yet.
        var target = await db.FeedbackNotifyTargets.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking()
            .SingleOrDefaultAsync(t => t.ConfirmTokenHash == hash && t.RemovedAt == null, ct);
        if (target?.ConfirmSentAt is not { } sent || now - sent > FeedbackUpdates.ConfirmWindow)
        {
            return false;
        }

        // A stop clears the token, so a token found was sent after any stop: confirming it is asking to hear again.
        // Checked again in the update, as a stop, a removal or a newer link may land in between. Pressing the button
        // twice confirms once.
        return await db.FeedbackNotifyTargets.IgnoreQueryFilters([KuproDbContext.TenantFilter])
            .Where(t => t.Id == target.Id && t.ConfirmTokenHash == hash && t.RemovedAt == null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(t => t.ConfirmedAt, t => t.ConfirmedAt != null && t.StoppedAt == null ? t.ConfirmedAt : now)
                .SetProperty(t => t.StoppedAt, (DateTimeOffset?)null), ct) == 1;
    }

    /// <summary>Stops every message to this address about this site, for good. Stopping twice is fine.</summary>
    public async Task<bool> StopAsync(string token, CancellationToken ct)
    {
        if (mail.StoppedTarget(token) is not { } id)
        {
            return false;
        }

        var now = clock.GetUtcNow();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // The link alone finds the target and its workspace, so there is no tenant to filter by.
        await db.FeedbackNotifyTargets.IgnoreQueryFilters([KuproDbContext.TenantFilter])
            // Asked again since the last stop: this says no to that too.
            .Where(t => t.Id == id && (t.StoppedAt == null || t.ConfirmSentAt > t.StoppedAt))
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.StoppedAt, now).SetProperty(t => t.ConfirmTokenHash, (byte[]?)null), ct);
        await EmailOutbox.DropAboutAsync(db, id, ct);
        return true;
    }

    /// <summary>The keys with reports waiting for a summary or the daily email, in every workspace.</summary>
    public static async Task<List<Guid>> PendingKeysAsync(KuproDbContext db, CancellationToken ct) =>
        // The job serves every workspace; each key is then handled in a scope set to its own.
        await db.FeedbackReports.IgnoreQueryFilters([KuproDbContext.TenantFilter]).Where(r => r.NotifyPending && r.KeyId != null)
            .Select(r => r.KeyId!.Value).Distinct().ToListAsync(ct);

    /// <summary>
    /// Sends one key's summary or daily email, if one is due: the reports waiting from before the hour began, or before
    /// the key's daily time. A key turned off drops what waits. Safe to run twice at once: each report is claimed once.
    /// </summary>
    public async Task SendDueAsync(Guid keyId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // The key's own workspace isn't known before reading it.
        var key = await db.FeedbackKeys.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking().SingleAsync(k => k.Id == keyId, ct);
        workspace.SetForSystem(key.WorkspaceId);
        var now = clock.GetUtcNow();
        var cutoff = key.Notify switch
        {
            FeedbackNotify.Each => new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero),
            FeedbackNotify.Daily => LastDaily(now, key.NotifyAtUtc),
            _ => now,
        };
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // One daily email per daily time, even if a report from before it was still being filed when it went out.
            if (key.Notify == FeedbackNotify.Daily && await db.FeedbackKeys
                    .Where(k => k.Id == keyId && (k.NotifiedThrough == null || k.NotifiedThrough < cutoff))
                    .ExecuteUpdateAsync(u => u.SetProperty(k => k.NotifiedThrough, cutoff), ct) == 0)
            {
                return;
            }

            var ids = await db.Database.SqlQuery<Guid>(
                $"""
                 UPDATE feedback_reports SET notify_pending = false
                 WHERE key_id = {keyId} AND notify_pending AND created_at < {cutoff}
                 RETURNING id AS "Value"
                 """).ToListAsync(ct);
            if (ids.Count == 0)
            {
                return;
            }

            var targets = await Confirmed(db, keyId).ToListAsync(ct);
            if (key.Notify != FeedbackNotify.Off && targets.Count > 0 && mail.CanLink)
            {
                var reports = await db.FeedbackReports.Where(r => ids.Contains(r.Id)).OrderBy(r => r.CreatedAt)
                    .Join(db.Issues, r => r.IssueId, i => i.Id, (r, i) => new FeedbackNotifyItem(i.Key, r.NotifyQuote))
                    .Take(ListedInBatch).ToListAsync(ct);
                var project = await db.Projects.Where(p => p.Id == key.ProjectId).Select(p => p.Key).SingleAsync(ct);
                var slug = await db.Workspaces.Where(w => w.Id == key.WorkspaceId).Select(w => w.Slug).SingleAsync(ct);
                var site = new FeedbackNotifySite(SiteOf(key), await WorkspaceNameAsync(db, ct));
                foreach (var target in targets)
                {
                    Sender(target).Batch(db, target, site, key.Notify == FeedbackNotify.Daily, reports, ids.Count, mail.AppLink($"/w/{slug}/p/{project}"));
                }

                await db.SaveChangesAsync(ct);
            }

            await tx.CommitAsync(ct);
        });
    }

    /// <summary>The most recent time it was <paramref name="atUtc"/>, as of <paramref name="now"/>.</summary>
    public static DateTimeOffset LastDaily(DateTimeOffset now, TimeOnly atUtc)
    {
        var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero) + atUtc.ToTimeSpan();
        return today <= now ? today : today.AddDays(-1);
    }

    /// <summary>The first line as a notification may quote it: plain text, and no link anyone could be led to.</summary>
    public static string? Quote(string? title)
    {
        var text = Links().Replace(title?.ReplaceLineEndings(" ").Trim() ?? "", "[link]");
        text = new string(text.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>Lower-cased, or null when it isn't a plain email address.</summary>
    public static string? Normalize(string? address)
    {
        var text = address?.Trim().ToLowerInvariant();
        return text is { Length: > 0 and <= 320 } && MailAddress.TryCreate(text, out var parsed) && parsed.Address == text && parsed.DisplayName.Length == 0
            ? text
            : null;
    }

    private static FeedbackNotifyTargetResponse Response(FeedbackNotifyTarget t, DateTimeOffset now) => new(
        t.Id,
        t.Channel,
        t.Address,
        t.StoppedAt is not null && !Waiting(t) ? FeedbackNotifyState.Stopped
            : Waiting(t) ? FeedbackNotifyState.Waiting
            : FeedbackNotifyState.Confirmed,
        t.CreatedAt,
        t.ConfirmSentAt,
        t.ConfirmedAt,
        t.StoppedAt,
        (Waiting(t) || t.StoppedAt is not null) && CanAsk(t, now) is null);

    /// <summary>Waiting for an answer: never confirmed and not stopped, or asked again since it stopped.</summary>
    private static bool Waiting(FeedbackNotifyTarget t) => t.StoppedAt is { } stopped
        ? t.ConfirmSentAt > stopped
        : t.ConfirmedAt is null;

    private static IssueError? CanAsk(FeedbackNotifyTarget t, DateTimeOffset now) =>
        t.ConfirmsSent >= FeedbackUpdates.MaxConfirms
            ? new IssueError("feedback_notify_limit", $"{t.Address} has been asked {FeedbackUpdates.MaxConfirms} times; Kupro asks no more.")
            : t.ConfirmSentAt is { } sent && now - sent < FeedbackUpdates.ConfirmAgainAfter
                ? new IssueError("feedback_notify_limit", $"{t.Address} was asked less than a day ago. Try again tomorrow.")
                : null;

    private async Task AskAsync(KuproDbContext db, FeedbackKey key, FeedbackNotifyTarget target, string owner, DateTimeOffset now, CancellationToken ct)
    {
        var token = TokenPrefix + BetaTokens.New();
        target.ConfirmTokenHash = BetaTokens.Hash(token);
        target.ConfirmSentAt = now;
        target.ConfirmsSent++;
        Sender(target).Confirm(db, target, new FeedbackNotifySite(SiteOf(key), await WorkspaceNameAsync(db, ct)), owner, token);
    }

    private static IQueryable<FeedbackNotifyTarget> Confirmed(KuproDbContext db, Guid keyId) =>
        db.FeedbackNotifyTargets.AsNoTracking()
            .Where(t => t.KeyId == keyId && t.RemovedAt == null && t.ConfirmedAt != null && t.StoppedAt == null);

    private FeedbackNotifyTarget Target(FeedbackKey key, FeedbackNotifyChannel channel, string address, Adder adder, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(),
        WorkspaceId = key.WorkspaceId,
        KeyId = key.Id,
        Channel = channel,
        Address = address,
        Language = adder.Language,
        AddedById = workspace.MemberId,
        CreatedAt = now,
    };

    private sealed record Adder(string Email, bool Verified, string Name, string Language);

    /// <summary>The person acting, for "already verified" and the language and name a confirmation is sent in.</summary>
    private async Task<Adder> AdderAsync(KuproDbContext db, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().Where(u => u.Id == workspace.UserId)
            .Select(u => new { u.Email, u.EmailVerified, u.DisplayName, u.Locale }).SingleAsync(ct);
        return new Adder(user.Email.Trim().ToLowerInvariant(), user.EmailVerified, user.DisplayName,
            user.Locale.StartsWith("da", StringComparison.OrdinalIgnoreCase) ? "da" : "en");
    }

    private Task<string> WorkspaceNameAsync(KuproDbContext db, CancellationToken ct)
    {
        var id = workspace.RequireWorkspaceId();
        return db.Workspaces.Where(w => w.Id == id).Select(w => w.Name).SingleAsync(ct);
    }

    private IFeedbackNotifySender Sender(FeedbackNotifyTarget target) => senders.Single(s => s.Channel == target.Channel);

    private static string SiteOf(FeedbackKey key) => key.Origins.Count > 0 ? new Uri(key.Origins[0]).Authority : key.Name;

    private static IssueError KeyNotFound(Guid id) => new("feedback_key_not_found", $"No feedback key {id}.");

    private static IssueError TargetNotFound(Guid id) => new("feedback_notify_target_not_found", $"No address {id} on this site's list.");

    /// <summary>URLs, and bare domains such as <c>evil.example</c>, which mail clients turn into links.</summary>
    [GeneratedRegex(@"(?i)\b(?:[a-z][a-z0-9+.-]*://\S+|www\.\S+|[\w-]+(?:\.[\w-]+)*\.[a-z]{2,}\b(?:/\S*)?)")]
    private static partial Regex Links();
}
