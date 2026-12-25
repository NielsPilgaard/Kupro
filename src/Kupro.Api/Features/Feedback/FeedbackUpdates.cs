using System.Security.Cryptography;
using System.Text;
using Kupro.Api.Data;
using Kupro.Api.Features.Beta;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Issues;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Feedback;

/// <summary>
/// Status emails to the people who sent feedback (task 047 §3): received, in progress, fixed, closed. Owns
/// FeedbackContact. Emails are staged in the transaction of the change they tell about and sent by the outbox job, so no
/// one moving a card waits for a mail server.
/// </summary>
public sealed class FeedbackUpdates(
    IDbContextFactory<KuproDbContext> dbFactory, WorkspaceContext workspace, FeedbackMail mail, EmailOutbox outbox, TimeProvider clock)
{
    public static readonly TimeSpan ConfirmWindow = TimeSpan.FromDays(7);

    /// <summary>An address that hasn't confirmed gets a new link with a new report, at most this often and this many times ever.</summary>
    public static readonly TimeSpan ConfirmAgainAfter = TimeSpan.FromDays(1);
    public const int MaxConfirms = 3;

    /// <summary>Reports a confirmation catches up on, newest first.</summary>
    private const int CatchUp = 20;

    /// <summary>How far a chain of duplicates is followed.</summary>
    private const int MaxChain = 5;

    /// <summary>
    /// What the widget tells the reporter about emails. The same for every address a site claims, so a report never shows
    /// who is known here.
    /// </summary>
    public async Task<FeedbackNotice> NoticeAsync(KuproDbContext db, bool on, string? email, bool verified, CancellationToken ct)
    {
        if (!on || !mail.CanLink || email is null)
        {
            return FeedbackNotice.None;
        }

        if (!verified)
        {
            return FeedbackNotice.Confirm;
        }

        var hash = HashOf(workspace.RequireWorkspaceId(), email);
        return await db.FeedbackContacts.AnyAsync(c => (c.Email == email || c.EmailHash == hash) && c.StoppedAt != null, ct)
            ? FeedbackNotice.None
            : FeedbackNotice.On;
    }

    /// <summary>
    /// Stages the first email about a new report: that it was received or, to an address no one has confirmed, the
    /// confirmation. Part of the intake's transaction; the caller saves.
    /// </summary>
    public async Task ReceivedAsync(KuproDbContext db, FeedbackReport report, string reference, string? locale, CancellationToken ct)
    {
        if (!mail.CanLink || report.ReporterEmail is not { } address)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var language = locale?.StartsWith("da", StringComparison.OrdinalIgnoreCase) == true ? "da" : "en";
        // An address whose reports were all deleted is known by its hash only: it gets its row back, stop and all.
        await LockAddressAsync(db, report.WorkspaceId, address, ct);
        var hash = HashOf(report.WorkspaceId, address);
        await db.FeedbackContacts.Where(c => c.EmailHash == hash && !db.FeedbackContacts.Any(o => o.Email == address))
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.Email, address).SetProperty(c => c.EmailHash, (byte[]?)null), ct);
        // Two first reports from one address at once: the second finds the first's row rather than failing on it.
        await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO feedback_contacts (id, workspace_id, email, language, confirms_sent, created_at)
             VALUES ({Guid.CreateVersion7()}, {report.WorkspaceId}, {address}, {language}, 0, {now})
             ON CONFLICT (workspace_id, email) DO UPDATE SET language = EXCLUDED.language
             """, ct);
        var contact = await db.FeedbackContacts.SingleAsync(c => c.Email == address, ct);
        if (contact.StoppedAt is not null)
        {
            return;
        }

        if (report.ReporterVerified)
        {
            contact.ConfirmedAt ??= now;
        }

        var news = News(report, reference);
        if (contact.ConfirmedAt is not null)
        {
            Stage(db, mail.Status(contact, news, FeedbackStage.Received), EmailKinds.FeedbackStatus);
            report.LastTold = FeedbackStage.Received;
            return;
        }

        if (contact.ConfirmsSent >= MaxConfirms || (contact.ConfirmSentAt is { } sent && now - sent < ConfirmAgainAfter))
        {
            return;
        }

        var token = BetaTokens.New();
        contact.ConfirmTokenHash = BetaTokens.Hash(token);
        contact.ConfirmSentAt = now;
        contact.ConfirmsSent++;
        Stage(db, mail.Confirm(contact, news, token), EmailKinds.FeedbackConfirm);
    }

    /// <summary>
    /// Tells the reporters of these issues, and of their duplicates, what changed. Call it after saving the change and
    /// before committing it; it saves what it stages. Asking again about the same state sends nothing.
    /// </summary>
    public async Task ChangedAsync(KuproDbContext db, IReadOnlyCollection<Guid> issueIds, CancellationToken ct)
    {
        if (issueIds.Count == 0 || !mail.CanLink)
        {
            return;
        }

        var ids = await WithDuplicatesAsync(db, issueIds, ct);
        await TellAsync(db, await Told(db).Where(r => ids.Contains(r.FollowsIssueId ?? r.IssueId)).ToListAsync(ct), ct);
    }

    /// <summary>
    /// A sprint close split this issue: it is done, but the rest of the work goes on in the new one, so that is the one
    /// its reporters and its duplicates' hear about from now on.
    /// </summary>
    public static async Task SplitAsync(KuproDbContext db, Guid original, Guid continuation, CancellationToken ct)
    {
        // Only the reports that end at this issue: a duplicate's follow the original, whichever of the two splits first.
        var roots = await RootsAsync(db, await WithDuplicatesAsync(db, [original], ct), ct);
        var ids = roots.Where(p => p.Value == original).Select(p => p.Key).ToList();
        await db.FeedbackReports.Where(r => ids.Contains(r.FollowsIssueId ?? r.IssueId))
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.FollowsIssueId, continuation), ct);
    }

    /// <summary>
    /// Before these issues are deleted (task 060 §2), in the caller's transaction. Reports that follow one of them, also
    /// as its duplicate, go back to their own issue. An address whose last report goes with them is replaced by its hash: the row has to stay, or
    /// the next report would start the emails again after a stop, or ask for a confirmation it already has.
    /// Returns the issues whose reporters follow their own again: once these are gone, pass them to <see cref="ChangedAsync"/>.
    /// </summary>
    public static async Task<List<Guid>> ForgetAsync(KuproDbContext db, Guid workspaceId, IReadOnlyCollection<Guid> issueIds, CancellationToken ct)
    {
        var followers = db.FeedbackReports.Where(r => r.FollowsIssueId != null && issueIds.Contains(r.FollowsIssueId.Value));
        var ownAgain = await followers.Where(r => !issueIds.Contains(r.IssueId)).Select(r => r.IssueId)
            .Union(db.IssueRelations.Where(r => r.Type == RelationType.Duplicates && issueIds.Contains(r.TargetId) && !issueIds.Contains(r.SourceId)).Select(r => r.SourceId))
            .ToListAsync(ct);
        await followers
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.FollowsIssueId, (Guid?)null), ct);
        var addresses = await db.FeedbackReports.Where(r => issueIds.Contains(r.IssueId) && r.ReporterEmail != null)
            .Select(r => r.ReporterEmail!).Distinct().OrderBy(e => e).ToListAsync(ct);
        foreach (var address in addresses)
        {
            await LockAddressAsync(db, workspaceId, address, ct);
            if (await db.FeedbackReports.AnyAsync(r => r.ReporterEmail == address && !issueIds.Contains(r.IssueId), ct))
            {
                continue;
            }

            var hash = HashOf(workspaceId, address);
            await db.FeedbackContacts.Where(c => c.Email == address).ExecuteUpdateAsync(u => u
                .SetProperty(c => c.Email, (string?)null)
                .SetProperty(c => c.EmailHash, hash)
                .SetProperty(c => c.Language, "en")
                .SetProperty(c => c.ConfirmTokenHash, (byte[]?)null), ct);
        }

        return ownAgain;
    }

    /// <summary>Until commit: a new report from the address and the delete of its last one take turns.</summary>
    private static Task<int> LockAddressAsync(KuproDbContext db, Guid workspaceId, string address, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({$"feedback-contact:{workspaceId}:{address}"}, 0))", ct);

    /// <summary>With the workspace in it, so the same address can't be matched across workspaces.</summary>
    private static byte[] HashOf(Guid workspaceId, string address) => SHA256.HashData(Encoding.UTF8.GetBytes($"{workspaceId}:{address}"));

    /// <summary>
    /// Confirms the address behind a confirmation link, and sends what its reports have come to since. False when the
    /// link is unknown, replaced by a newer one or too old.
    /// </summary>
    public async Task<bool> ConfirmAsync(string token, CancellationToken ct)
    {
        var hash = BetaTokens.Hash(token);
        var now = clock.GetUtcNow();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // The link alone finds the contact and its workspace, so there is no tenant to filter by yet.
        var contact = await db.FeedbackContacts.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking()
            .SingleOrDefaultAsync(c => c.ConfirmTokenHash == hash && c.StoppedAt == null, ct);
        if (contact?.ConfirmSentAt is not { } sent || now - sent > ConfirmWindow)
        {
            return false;
        }

        workspace.SetForSystem(contact.WorkspaceId);
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Pressing the button twice confirms once; a stop in between wins.
            await db.FeedbackContacts.Where(c => c.Id == contact.Id && c.StoppedAt == null && c.ConfirmedAt == null)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.ConfirmedAt, now), ct);
            await TellAsync(db, await Told(db).Where(r => r.ReporterEmail == contact.Email)
                .OrderByDescending(r => r.CreatedAt).Take(CatchUp).ToListAsync(ct), ct, waitForChanges: true);
            await tx.CommitAsync(ct);
        });
        return true;
    }

    /// <summary>Stops every email about feedback from this workspace to the address behind a stop link. False when the token isn't ours.</summary>
    public async Task<bool> StopAsync(string token, CancellationToken ct)
    {
        if (mail.StoppedContact(token) is not { } id)
        {
            return false;
        }

        var now = clock.GetUtcNow();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // The link alone finds the contact and its workspace, so there is no tenant to filter by.
        await db.FeedbackContacts.IgnoreQueryFilters([KuproDbContext.TenantFilter]).Where(c => c.Id == id && c.StoppedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.StoppedAt, now).SetProperty(c => c.ConfirmTokenHash, (byte[]?)null), ct);
        return true;
    }

    /// <summary>
    /// Reports whose reporter can hear about them. One without a site came before status emails: no one told its
    /// reporter that any would come.
    /// </summary>
    private static IQueryable<FeedbackReport> Told(KuproDbContext db) =>
        db.FeedbackReports.AsNoTracking().Where(r => r.ReporterEmail != null && r.Site != null);

    /// <summary>These issues and the ones that duplicate them, directly or through another duplicate.</summary>
    private static async Task<HashSet<Guid>> WithDuplicatesAsync(KuproDbContext db, IEnumerable<Guid> issueIds, CancellationToken ct)
    {
        var ids = issueIds.ToHashSet();
        var edge = ids.ToList();
        for (var depth = 0; depth < MaxChain && edge.Count > 0; depth++)
        {
            var targets = edge;
            edge = (await db.IssueRelations.Where(r => r.Type == RelationType.Duplicates && targets.Contains(r.TargetId))
                .Select(r => r.SourceId).ToListAsync(ct)).Where(ids.Add).ToList();
        }

        return ids;
    }

    /// <summary>
    /// Stages an email for each report whose issue has reached a stage its confirmed reporter wasn't told about.
    /// <paramref name="waitForChanges"/>: a confirmation waits for changes to the issues that haven't committed, since
    /// those can't see the confirmation and so tell no one.
    /// </summary>
    private async Task TellAsync(KuproDbContext db, List<FeedbackReport> reports, CancellationToken ct, bool waitForChanges = false)
    {
        var addresses = reports.Select(r => r.ReporterEmail).OfType<string>().Distinct().ToList();
        if (addresses.Count == 0 || !mail.CanLink)
        {
            return;
        }

        var contacts = await db.FeedbackContacts.AsNoTracking()
            .Where(c => c.Email != null && addresses.Contains(c.Email) && c.ConfirmedAt != null && c.StoppedAt == null)
            .ToDictionaryAsync(c => c.Email!, ct);
        var keyIds = reports.Select(r => r.KeyId).OfType<Guid>().Distinct().ToList();
        var on = await db.FeedbackKeys.Where(k => keyIds.Contains(k.Id) && k.StatusEmails).Select(k => k.Id).ToListAsync(ct);
        var due = reports.Where(r => r.ReporterEmail is { } e && contacts.ContainsKey(e) && r.KeyId is { } k && on.Contains(k)).ToList();
        if (due.Count == 0)
        {
            return;
        }

        var roots = await RootsAsync(db, due.Select(r => r.FollowsIssueId ?? r.IssueId).ToHashSet(), ct);
        if (waitForChanges)
        {
            // Held until commit, so a change that comes after waits too and then sees the confirmation.
            var locked = roots.Values.Distinct().ToArray();
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM issues WHERE id = ANY({locked}) FOR SHARE", ct);
        }

        var issueIds = roots.Values.Concat(due.Select(r => r.IssueId)).Distinct().ToList();
        var issues = await db.Issues.AsNoTracking().Where(i => issueIds.Contains(i.Id))
            .Select(i => new { i.Id, i.Key, i.State }).ToDictionaryAsync(i => i.Id, ct);
        foreach (var report in due)
        {
            // Either can have been deleted since the reports were read.
            if (!issues.TryGetValue(roots[report.FollowsIssueId ?? report.IssueId], out var followed) || !issues.TryGetValue(report.IssueId, out var own))
            {
                continue;
            }

            var stage = StageOf(followed.State);
            if (stage == FeedbackStage.Received || stage == report.LastTold)
            {
                continue;
            }

            // Two changes at once, to an issue and its duplicate say: only the one that moves the stage sends.
            if (await db.FeedbackReports.Where(r => r.Id == report.Id && r.LastTold != stage)
                    .ExecuteUpdateAsync(u => u.SetProperty(r => r.LastTold, stage), ct) == 1)
            {
                Stage(db, mail.Status(contacts[report.ReporterEmail!], News(report, own.Key), stage), EmailKinds.FeedbackStatus);
            }
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>For the outbox job's next pass: no one sends it right after the commit, so the usual minute's wait for that is dropped.</summary>
    private void Stage(KuproDbContext db, EmailMessage message, string kind) => outbox.Add(db, message, kind).NextAttemptAt = clock.GetUtcNow();

    /// <summary>For each issue the one it duplicates, followed to the end; the issue itself when it duplicates none.</summary>
    private static async Task<Dictionary<Guid, Guid>> RootsAsync(KuproDbContext db, HashSet<Guid> ids, CancellationToken ct)
    {
        var roots = ids.ToDictionary(id => id);
        for (var depth = 0; depth < MaxChain; depth++)
        {
            var current = roots.Values.Distinct().ToList();
            var originals = (await db.IssueRelations.AsNoTracking()
                    .Where(r => r.Type == RelationType.Duplicates && current.Contains(r.SourceId))
                    .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
                    .Select(r => new { r.SourceId, r.TargetId }).ToListAsync(ct))
                .GroupBy(r => r.SourceId).ToDictionary(g => g.Key, g => g.First().TargetId);
            if (originals.Count == 0)
            {
                break;
            }

            foreach (var (id, root) in roots.ToList())
            {
                roots[id] = originals.GetValueOrDefault(root, root);
            }
        }

        return roots;
    }

    private static FeedbackStage StageOf(IssueState state) => state switch
    {
        IssueState.InProgress or IssueState.InReview => FeedbackStage.InProgress,
        IssueState.Done => FeedbackStage.Fixed,
        IssueState.Canceled => FeedbackStage.Closed,
        _ => FeedbackStage.Received,
    };

    private static FeedbackNews News(FeedbackReport report, string reference) =>
        new(reference, report.Site!, report.ReporterVerified ? FeedbackIssue.Title(report.RawDescription) : null, report.CreatedAt);
}
