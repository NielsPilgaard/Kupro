using System.Threading.RateLimiting;
using Kupro.Api.Data;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Attachments;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kupro.Api.Features.Feedback;

/// <summary>
/// The anonymous intake (task 047 §2, direct mode): a browser posts a report with a publishable key, and it becomes an
/// issue with the <c>feedback</c> label in the key's project, filed by the workspace's <c>feedback widget</c> agent.
/// The key alone finds the workspace; nothing in the request names one. Owns FeedbackReport.
/// </summary>
public sealed partial class FeedbackIntakeService(
    IDbContextFactory<KuproDbContext> dbFactory,
    WorkspaceContext workspace,
    IssueService issues,
    ObjectStorage storage,
    FeedbackAddressLimiter addresses,
    FeedbackUpdates updates,
    FeedbackNotifications notifications,
    IOptions<FeedbackOptions> options,
    TimeProvider clock,
    ILogger<FeedbackIntakeService> logger)
{
    public const string KeyHeader = "X-Kupro-Feedback-Key";
    public const string Label = "feedback";

    /// <summary>How often a key's <see cref="FeedbackKey.LastSeenAt"/> moves forward at most.</summary>
    public static readonly TimeSpan SeenEvery = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The key's appearance for the widget, so an Owner changes the button without redeploying the site. A request from
    /// an allowed site also marks the key as seen, at most every <see cref="SeenEvery"/>, so a page load costs no write.
    /// </summary>
    /// <param name="allowedOnly">
    /// Answer only where a report would be taken: refuse a site the key doesn't allow, rather than only not marking it as
    /// seen, and a key whose agent is deactivated.
    /// </param>
    public async Task<IssueResult<FeedbackAppearance>> ConfigAsync(string? key, string? origin, CancellationToken ct, bool allowedOnly = false)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await Active(db, key)
                .Select(k => new { k.Id, k.WorkspaceId, k.AgentId, k.Origins, k.LastSeenAt, Appearance = new FeedbackAppearance(k.Trigger, k.Position, k.ButtonText, k.Accent) })
                .SingleOrDefaultAsync(ct) is not { } found)
        {
            return InvalidKey;
        }

        var site = FeedbackKeyService.NormalizeOrigin(origin);
        var allowed = site is not null && found.Origins.Contains(site);
        if (allowedOnly && !allowed)
        {
            return OriginNotAllowed;
        }

        if (allowedOnly && !await ActiveAgent(db, found.WorkspaceId, found.AgentId).AnyAsync(m => m.UserId != null, ct))
        {
            return InvalidKey;
        }

        var now = clock.GetUtcNow();
        if (allowed && (found.LastSeenAt is not { } seen || now - seen >= SeenEvery))
        {
            // The key alone finds the workspace (see Active), hence no tenant filter. The conditions are asked again
            // in the write: another page load may have marked the key, or an Owner removed the site, since the read.
            var due = now - SeenEvery;
            await db.FeedbackKeys.IgnoreQueryFilters([KuproDbContext.TenantFilter])
                .Where(k => k.Id == found.Id && k.Origins.Contains(site!) && (k.LastSeenAt == null || k.LastSeenAt <= due))
                .ExecuteUpdateAsync(u => u.SetProperty(k => k.LastSeenAt, now), ct);
        }

        return found.Appearance;
    }

    /// <param name="verified">The reporter is signed in here with a verified address, rather than named by a site.</param>
    public async Task<IssueResult<FeedbackReceived>> SendAsync(
        string? key, string? origin, string? address, FeedbackRequest request, CancellationToken ct, bool verified = false)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var found = await Active(db, key).SingleOrDefaultAsync(ct);
        // The agent acts for its owner (ADR-001 attribution).
        var owner = found is null ? null : await ActiveAgent(db, found.WorkspaceId, found.AgentId).Select(m => m.UserId).FirstOrDefaultAsync(ct);
        if (found is null || owner is null)
        {
            return InvalidKey;
        }

        if (FeedbackKeyService.NormalizeOrigin(origin) is not { } site || !found.Origins.Contains(site))
        {
            return OriginNotAllowed;
        }

        if (Invalid(request) is { } invalid)
        {
            return invalid;
        }

        using var lease = addresses.Acquire(address ?? "unknown");
        if (!lease.IsAcquired)
        {
            return TooMany;
        }

        // From here on the report is the feedback agent's work in the key's workspace.
        var slug = await db.Workspaces.Where(w => w.Id == found.WorkspaceId).Select(w => w.Slug).SingleAsync(ct);
        workspace.Set(new WorkspaceAccess(WorkspaceAccessOutcome.Allowed, found.WorkspaceId, found.AgentId, WorkspaceRole.Member),
            slug, owner.Value, FeedbackKeyService.AgentName);
        workspace.Surface = Surface.Feedback;
        var project = await db.Projects.Where(p => p.Id == found.ProjectId).Select(p => p.Key).SingleAsync(ct);

        var reporter = Reporter(request.Reporter);
        var notice = await updates.NoticeAsync(db, found.StatusEmails, reporter?.Email, verified, ct);
        if (await FiledBeforeAsync(db, found.Id, request.SubmissionId, ct) is { } before)
        {
            return new FeedbackReceived(before, notice);
        }

        var now = clock.GetUtcNow();
        var since = now.AddHours(-1);
        var recent = db.FeedbackReports.Where(r => r.KeyId == found.Id && r.CreatedAt > since);
        // By address too: a new ref with each report would otherwise send someone else's address email after email.
        var (who, email) = (reporter?.Ref, reporter?.Email);
        if (await recent.CountAsync(ct) >= options.Value.ReportsPerKeyPerHour
            || ((who ?? email) is not null && await recent.CountAsync(
                r => (who != null && r.ReporterRef == who) || (email != null && r.ReporterEmail == email), ct) >= options.Value.ReportsPerReporterPerHour))
        {
            return TooMany;
        }

        // The files go to storage before the issue is filed, so a storage failure leaves nothing behind and a retry
        // starts clean; if filing then fails, the files are deleted again.
        var shot = storage.Enabled ? request.Screenshot : null;
        var copies = new List<Attachment>();
        if (shot is not null)
        {
            copies.Add(Copy(found, shot.ContentType, shot.Masked.Length, ownerOnly: false));
            if (shot.Raw is { } raw)
            {
                copies.Add(Copy(found, shot.ContentType, raw.Length, ownerOnly: true));
            }
        }

        var stored = new List<string>();
        var reportId = Guid.CreateVersion7();
        try
        {
            for (var i = 0; i < copies.Count; i++)
            {
                var objectKey = $"{found.WorkspaceId}/{copies[i].Id}";
                await storage.PutBytesAsync(objectKey, i == 0 ? shot!.Masked : shot!.Raw!, shot.ContentType, ct);
                stored.Add(objectKey);
            }

            var description = request.DescriptionRedacted is { Length: > 0 } redacted ? redacted : FeedbackRedaction.Redact(request.Description);
            // The screenshots and the report are committed with the issue, so no reader ever sees one without the other.
            var created = await issues.CreateManyAsync(
            [
                new CreateIssueRequest(
                    project,
                    FeedbackIssue.Title(description),
                    Description: FeedbackIssue.Body(description, copies.FirstOrDefault()?.Id, request.Screenshot is not null && !storage.Enabled, request),
                    Priority: request.Priority,
                    Labels: request.Kind is { } kind ? [Label, kind.ToString().ToLowerInvariant()] : [Label]),
            ], async (filing, ids) =>
            {
                foreach (var copy in copies)
                {
                    copy.IssueId = ids[0];
                    filing.Attachments.Add(copy);
                }

                var report = new FeedbackReport
                {
                    Id = reportId,
                    WorkspaceId = found.WorkspaceId,
                    IssueId = ids[0],
                    KeyId = found.Id,
                    ReporterRef = reporter?.Ref,
                    ReporterName = reporter?.Name,
                    ReporterEmail = reporter?.Email,
                    RawDescription = request.Description,
                    RawScreenshotId = copies.Count > 1 ? copies[1].Id : null,
                    MarkX = request.Mark?.X,
                    MarkY = request.Mark?.Y,
                    SubmissionId = request.SubmissionId,
                    Site = new Uri(site).Authority,
                    ReporterVerified = verified,
                    CreatedAt = now,
                };
                filing.FeedbackReports.Add(report);
                var issue = filing.Issues.Local.Single(i => i.Id == ids[0]);
                if (found.StatusEmails)
                {
                    await updates.ReceivedAsync(filing, report, issue.Key, request.Context?.Locale, ct);
                }

                await notifications.ReportedAsync(filing, found, report, issue.Key, issue.Title, $"/w/{slug}/p/{project}?issue={issue.Key}", ct);

                await filing.FeedbackKeys.Where(k => k.Id == found.Id).ExecuteUpdateAsync(u => u.SetProperty(k => k.LastUsedAt, now), ct);
            }, ct);
            if (created.Error is { } error)
            {
                await DeleteAsync(stored);
                return error;
            }

            return new FeedbackReceived(created.Value![0].Key, notice);
        }
        catch (Exception ex)
        {
            // The commit may have gone through and only the read after it failed: then the report is filed, its files stay
            // and the reporter hears so, rather than sending it twice.
            if (await FiledAsAsync(reportId, stored, ex) is { } reference)
            {
                return new FeedbackReceived(reference, notice);
            }

            // Sent twice at once: the other one filed it first.
            if (ex is DbUpdateException && await FiledBeforeAsync(db, found.Id, request.SubmissionId, ct) is { } first)
            {
                return new FeedbackReceived(first, notice);
            }

            throw;
        }
    }

    /// <summary>The issue key a report with this submission id already got, or null.</summary>
    private static async Task<string?> FiledBeforeAsync(KuproDbContext db, Guid keyId, Guid? submissionId, CancellationToken ct) =>
        submissionId is null
            ? null
            : await db.FeedbackReports.Where(r => r.KeyId == keyId && r.SubmissionId == submissionId)
                .Select(r => db.Issues.Where(i => i.Id == r.IssueId).Select(i => i.Key).FirstOrDefault())
                .SingleOrDefaultAsync(ct);

    /// <summary>
    /// The key of the issue a report was filed as, or null when it wasn't, with its stored files deleted. If the database
    /// can't say, the files stay: a leftover file is better than a filed report without its screenshots.
    /// </summary>
    private async Task<string?> FiledAsAsync(Guid reportId, List<string> stored, Exception cause)
    {
        string? reference;
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(CancellationToken.None);
            reference = await db.FeedbackReports.Where(r => r.Id == reportId)
                .Select(r => db.Issues.Where(i => i.Id == r.IssueId).Select(i => i.Key).FirstOrDefault())
                .SingleOrDefaultAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogOutcomeUnknown(logger, reportId, string.Join(", ", stored), ex);
            return null;
        }

        if (reference is null)
        {
            await DeleteAsync(stored);
        }
        else
        {
            LogFiledDespite(logger, reference, cause);
        }

        return reference;
    }

    /// <summary>One copy of the screenshot as an attachment of the feedback agent; the raw copy is Owner-only.</summary>
    private Attachment Copy(FeedbackKey key, string contentType, long size, bool ownerOnly) => new()
    {
        Id = Guid.CreateVersion7(),
        WorkspaceId = key.WorkspaceId,
        UploadedById = key.AgentId,
        FileName = $"{(ownerOnly ? "screenshot-unmasked" : "screenshot")}.{contentType.Split('/')[1].Replace("jpeg", "jpg", StringComparison.Ordinal)}",
        ContentType = contentType,
        Size = size,
        Ready = true,
        OwnerOnly = ownerOnly,
        CreatedAt = clock.GetUtcNow(),
    };

    /// <summary>Removes stored files of a report that didn't file; each is tried, whatever the others do.</summary>
    private async Task DeleteAsync(List<string> stored)
    {
        foreach (var objectKey in stored)
        {
            try
            {
                await storage.DeleteAsync(objectKey, CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogCleanupFailed(logger, objectKey, ex);
            }
        }
    }

    /// <summary>What only Owners see of a feedback issue, on the web (D2).</summary>
    public async Task<IssueResult<FeedbackReportResponse>> GetReportAsync(string issueKey, CancellationToken ct)
    {
        if (!workspace.WebSession)
        {
            return new IssueError("feedback_web_only", "The reporter's own copy is shown only in the web app, to Owners.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var asked = await IssueKeys.FindOneAsync(db, issueKey, ct);
        if (asked.Error is { } missing)
        {
            return missing;
        }

        var issue = asked.Value!;
        var report = await db.FeedbackReports.AsNoTracking()
            .Where(r => r.IssueId == issue.Id)
            .Select(r => new
            {
                r.RawDescription,
                r.RawScreenshotId,
                r.MarkX,
                r.MarkY,
                r.ReporterRef,
                r.ReporterName,
                r.ReporterEmail,
                Key = db.FeedbackKeys.Where(k => k.Id == r.KeyId).Select(k => k.Name).FirstOrDefault(),
                r.CreatedAt,
            })
            .SingleOrDefaultAsync(ct);
        return report is null
            ? new IssueError("feedback_report_not_found", $"{issue.Key} didn't come from the feedback widget.")
            : new FeedbackReportResponse(
                issue.Key,
                report.RawDescription,
                report.RawScreenshotId,
                report.MarkX is { } x && report.MarkY is { } y ? new FeedbackMark(x, y) : null,
                report is { ReporterRef: null, ReporterName: null, ReporterEmail: null }
                    ? null
                    : new FeedbackReporter(report.ReporterRef, report.ReporterName, report.ReporterEmail),
                report.Key,
                report.CreatedAt);
    }

    /// <summary>Checks a validator can't: that the images are what they say, and the host context's sizes.</summary>
    private static IssueError? Invalid(FeedbackRequest request)
    {
        if (request.Screenshot is { } shot
            && (!IsImage(shot.Masked, shot.ContentType) || (shot.Raw is { } raw && !IsImage(raw, shot.ContentType))))
        {
            return new IssueError("screenshot_invalid", $"The screenshot isn't a {shot.ContentType} image.");
        }

        if (request.Actions?.Any(a => a is null) == true)
        {
            return new IssueError("actions_invalid", "An action can't be null.");
        }

        // The JSON reader takes any number for an enum.
        if ((request.Kind is { } kind && !Enum.IsDefined(kind)) || !Enum.IsDefined(request.Priority))
        {
            return new IssueError("report_invalid", "The kind is bug or idea, and the priority none, low, medium, high or urgent.");
        }

        return request.Context?.Extra?.Any(e => e.Key.Length is 0 or > 40 || e.Value is null || e.Value.Length > 200) == true
            ? new IssueError("context_invalid", "Context extras have names of 1-40 characters and values up to 200.")
            : null;
    }

    private static bool IsImage(byte[] bytes, string contentType) => contentType switch
    {
        "image/png" => bytes.AsSpan().StartsWith((byte[])[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
        "image/jpeg" => bytes.AsSpan().StartsWith((byte[])[0xFF, 0xD8, 0xFF]),
        "image/webp" => bytes.Length > 12 && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) && bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8),
        _ => false,
    };

    private static FeedbackReporter? Reporter(FeedbackReporter? reporter)
    {
        static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        var cleaned = reporter is null ? null : new FeedbackReporter(Text(reporter.Ref), Text(reporter.Name), Text(reporter.Email)?.ToLowerInvariant());
        return cleaned is { Ref: null, Name: null, Email: null } ? null : cleaned;
    }

    /// <summary>
    /// Active keys by their text, across workspaces: the anonymous intake has no workspace yet, and the key is what
    /// finds it (ADR-009), so the tenant filter is bypassed for this one lookup.
    /// </summary>
    private static IQueryable<FeedbackKey> Active(KuproDbContext db, string? key) =>
        db.FeedbackKeys.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking()
            .Where(k => k.Key == (key ?? "").Trim() && k.RevokedAt == null);

    /// <summary>The key's agent while it may file. No workspace is resolved yet, hence no tenant filter.</summary>
    private static IQueryable<Member> ActiveAgent(KuproDbContext db, Guid workspaceId, Guid agentId) =>
        db.Members.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking()
            .Where(m => m.Id == agentId && m.WorkspaceId == workspaceId && m.Status == MemberStatus.Active);

    private static IssueError InvalidKey => new("feedback_key_invalid", "This feedback key doesn't exist or was revoked.");

    private static IssueError OriginNotAllowed =>
        new("origin_not_allowed", "This key doesn't take reports from this site. An Owner adds it in Settings → Feedback.");

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't delete {ObjectKey} of a feedback report that didn't file")]
    private static partial void LogCleanupFailed(ILogger logger, string objectKey, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't tell whether feedback report {ReportId} was filed; its files stay: {ObjectKeys}")]
    private static partial void LogOutcomeUnknown(ILogger logger, Guid reportId, string objectKeys, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Feedback report {IssueKey} was filed, but reading it back failed")]
    private static partial void LogFiledDespite(ILogger logger, string issueKey, Exception exception);

    private static IssueError TooMany => new("feedback_rate_limited", "Too many reports from here. Try again in an hour.");
}

/// <summary>The per-address limit on the anonymous intake, in memory: an hour's fixed window per client address.</summary>
public sealed class FeedbackAddressLimiter(IOptions<FeedbackOptions> options) : IDisposable
{
    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.Create<string, string>(address =>
        RateLimitPartition.GetFixedWindowLimiter(address, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, options.Value.ReportsPerAddressPerHour),
            Window = TimeSpan.FromHours(1),
            QueueLimit = 0,
        }));

    public RateLimitLease Acquire(string address) => _limiter.AttemptAcquire(address);

    public void Dispose() => _limiter.Dispose();
}
