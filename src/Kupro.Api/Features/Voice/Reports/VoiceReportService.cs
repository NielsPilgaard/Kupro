using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kupro.Api.Data;
using Kupro.Api.Features.Attachments;
using Kupro.Api.Features.Beta;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Operators;
using Kupro.Api.Features.Outbox;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kupro.Api.Features.Voice.Reports;

/// <summary>
/// Voice reports (task 059): a failed voice command a person chose to send to Kupro. Owns <see cref="VoiceReport"/>,
/// <see cref="VoiceReportConsent"/> and the <c>voice-reports/</c> objects. Nothing exists before the person's yes, and
/// everything is deleted within 30 days.
/// </summary>
/// <remarks>
/// A report is the person's, and Kupro's operators review them, so neither side has a current workspace: reads use
/// <c>IgnoreQueryFilters([TenantFilter])</c> (ADR-009), bound to the person's own id, or behind
/// <see cref="OperatorAttribute"/>. No route lets a workspace's Owner or members reach one.
/// </remarks>
public sealed partial class VoiceReportService(
    IDbContextFactory<KuproDbContext> dbFactory,
    ObjectStorage storage,
    IOptions<VoiceReportOptions> options,
    IOptions<BetaOptions> beta,
    EmailOutbox outbox,
    IConfiguration configuration,
    VoiceReportMetrics metrics,
    TimeProvider clock,
    ILogger<VoiceReportService> logger)
{
    /// <summary>The current consent text in docs/voice-report-consent.md. A changed text is a new version.</summary>
    public const int ConsentTextVersion = 1;

    /// <summary>What people are promised: the recording and the text are gone by this day.</summary>
    public const int RetentionDays = 30;

    public const int ConsentRetentionMonths = 12;

    /// <summary>The hourly job deletes a day early, so an outage of the job doesn't break the promise.</summary>
    private const int PurgeAfterDays = RetentionDays - 1;

    /// <summary>The inbox is told when an unreviewed report has this long left.</summary>
    private const int ReminderDays = 7;

    private const string Prefix = "voice-reports/";

    /// <summary>An object or row this young may belong to a report being sent right now.</summary>
    private static readonly TimeSpan OrphanAge = TimeSpan.FromHours(1);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>The stored text object: what the person sent, and the operators' note about it.</summary>
    private sealed record StoredText(VoiceReportContent Content, string? OperatorNote);

    /// <summary>What clients see of the workspace's setting: null while this server doesn't take reports at all.</summary>
    internal static VoiceReportSetting? Offer(VoiceReportSetting setting, VoiceReportOptions options, ObjectStorage storage) =>
        options.Enabled != false && storage.Enabled ? setting : null;

    // ---------------------------------------------------------------- the person

    /// <summary>Stores one report. The caller has shown the consent text and the person has said yes to this recording.</summary>
    public async Task<IssueResult<MyVoiceReport>> CreateAsync(WorkspaceContext workspace, CreateVoiceReportRequest request, CancellationToken ct)
    {
        if (options.Value.Enabled == false || !storage.Enabled)
        {
            return ReportsOff("This server doesn't take voice reports.");
        }

        var transcript = Clean(request.Transcript);
        if (request.Audio is null && transcript is null)
        {
            return new IssueError("voice_report_empty", "Send the recording, the words, or both.");
        }

        if (request.Audio is { } audio && !VoiceReportAudio.IsUtterance(audio))
        {
            return new IssueError("invalid_audio", "The recording must be a 16 kHz mono 16-bit WAV of about 25 seconds at most.");
        }

        // JSON takes enums as numbers too: an undefined one would be stored, shown and become a metric label.
        if (!Defined(request))
        {
            return new IssueError("validation", "A value in the report isn't one Kupro knows.");
        }

        var now = clock.GetUtcNow();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var workspaceId = workspace.RequireWorkspaceId();
        if (await db.Workspaces.Where(w => w.Id == workspaceId).Select(w => w.VoiceReports).SingleAsync(ct) == VoiceReportSetting.Off)
        {
            return ReportsOff("This workspace has turned voice reports off.");
        }

        var report = new VoiceReport
        {
            Id = Guid.CreateVersion7(),
            WorkspaceId = workspaceId,
            UserId = workspace.UserId,
            Trigger = request.Trigger,
            Language = request.Language,
            AudioSeconds = request.Audio is { } wav ? Math.Round(Wav.Seconds(wav), 1) : null,
            CreatedAt = now,
        };
        var consent = new VoiceReportConsent
        {
            Id = report.Id,
            UserId = report.UserId,
            At = now,
            Surface = workspace.Surface,
            TextVersion = request.ConsentTextVersion,
            TextLanguage = request.ConsentTextLanguage,
        };
        var text = new StoredText(new VoiceReportContent(transcript, request.Reading, Clean(request.Note), request.Route,
            Clean(request.Button), Clean(request.Browser), Clean(request.Os), Clean(request.AppVersion), request.LatencyMs), null);

        var sent = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            // One send per person at a time, so two at once can't both pass the limit. Counted on the consents:
            // deleting a report doesn't make room for another.
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"voice-report-user:" + report.UserId}, 0))", ct);
            var since = now.AddDays(-1);
            if (await db.VoiceReportConsents.CountAsync(c => c.UserId == report.UserId && c.At > since, ct) >= options.Value.PerPersonPerDay)
            {
                return false;
            }

            db.VoiceReports.Add(report);
            db.VoiceReportConsents.Add(consent);

            // Objects first: a row always has its objects. If the row fails, the hourly sweep deletes them.
            await WriteTextAsync(report, text, ct);
            if (request.Audio is not null)
            {
                await storage.PutBytesAsync(AudioKey(report), request.Audio, VoiceReportAudio.ContentType, ct);
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return true;
        });
        if (!sent)
        {
            return new IssueError("voice_report_limit", $"You can send {options.Value.PerPersonPerDay} reports a day. Thank you for the ones you sent.");
        }

        metrics.Count(report.Trigger, "sent");
        return Mine(report, workspace.Slug);
    }

    public async Task<MyVoiceReportPage> ListMineAsync(Guid userId, int? limit, string? cursor, CancellationToken ct)
    {
        var (offset, take) = Page(limit, cursor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await Reports(db).AsNoTracking().Where(r => r.UserId == userId)
            .OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id).Skip(offset).Take(take + 1)
            .Select(r => new { Report = r, Workspace = db.Workspaces.Where(w => w.Id == r.WorkspaceId).Select(w => w.Slug).First() })
            .ToListAsync(ct);
        return new MyVoiceReportPage(rows.Take(take).Select(r => Mine(r.Report, r.Workspace)).ToList(),
            rows.Count > take ? Cursor(offset + take) : null);
    }

    /// <summary>One of the person's own reports with what they sent; another person's is not found.</summary>
    public async Task<IssueResult<MyVoiceReportDetail>> GetMineAsync(Guid userId, Guid id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await Reports(db).AsNoTracking().Where(r => r.Id == id && r.UserId == userId)
            .Select(r => new { Report = r, Workspace = db.Workspaces.Where(w => w.Id == r.WorkspaceId).Select(w => w.Slug).First() })
            .SingleOrDefaultAsync(ct);
        return row is null
            ? NotFound(id)
            : new MyVoiceReportDetail(Mine(row.Report, row.Workspace), (await ReadTextAsync(row.Report, ct))?.Content);
    }

    public async Task<IssueResult<Stream>> GetMyAudioAsync(Guid userId, Guid id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await Reports(db).AsNoTracking().SingleOrDefaultAsync(r => r.Id == id && r.UserId == userId, ct) is { } report
            ? await AudioAsync(report, ct)
            : NotFound(id);
    }

    /// <summary>Deletes the recording and the text now, which withdraws the consent. False when it isn't the person's.</summary>
    public Task<bool> DeleteMineAsync(Guid userId, Guid id, CancellationToken ct) =>
        LockedAsync(id, async (db, report, counts) =>
        {
            if (report is null || report.UserId != userId)
            {
                return false;
            }

            await EraseAsync(db, report, VoiceReportDeletion.Person, counts, ct);
            db.VoiceReports.Remove(report);
            return true;
        }, ct);

    // ---------------------------------------------------------------- operators

    public async Task<OperatorVoiceReportPage> ListAsync(VoiceReportTrigger? trigger, string? language, VoiceReportStatus? status,
        int? limit, string? cursor, CancellationToken ct)
    {
        var (offset, take) = Page(limit, cursor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = Reports(db).AsNoTracking()
            .Where(r => (trigger == null || r.Trigger == trigger) && (language == null || r.Language == language) && (status == null || r.Status == status));
        var total = await rows.CountAsync(ct);
        var page = await rows
            .OrderBy(r => r.Status == VoiceReportStatus.New ? 0 : r.Status == VoiceReportStatus.Fixing ? 1 : 2)
            .ThenBy(r => r.CreatedAt).ThenBy(r => r.Id)
            .Skip(offset).Take(take).ToListAsync(ct);
        return new OperatorVoiceReportPage(page.Select(ForOperator).ToList(), total, offset + take < total ? Cursor(offset + take) : null);
    }

    /// <summary>Counts only: the one part of reports an operator's agent may read (D5).</summary>
    public async Task<OperatorVoiceReportSummary> SummaryAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var groups = await Reports(db).GroupBy(r => r.Status)
            .Select(g => new { Status = g.Key, Count = g.Count(), Corpus = g.Count(r => r.CorpusCase), Oldest = g.Min(r => r.CreatedAt) })
            .ToListAsync(ct);
        int Count(VoiceReportStatus status) => groups.Where(g => g.Status == status).Sum(g => g.Count);
        return new OperatorVoiceReportSummary(Count(VoiceReportStatus.New), Count(VoiceReportStatus.Fixing), Count(VoiceReportStatus.Closed),
            groups.Sum(g => g.Corpus),
            groups.Where(g => g.Status == VoiceReportStatus.New).Select(g => (int?)DaysLeft(g.Oldest)).SingleOrDefault());
    }

    public async Task<IssueResult<OperatorVoiceReportDetail>> OpenAsync(Guid operatorId, Guid id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await Reports(db).AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) is not { } report)
        {
            return NotFound(id);
        }

        // Logged before it is read: no reading without a trace.
        Log(db, operatorId, OperatorActionKind.OpenVoiceReport, id);
        await db.SaveChangesAsync(ct);
        var text = await ReadTextAsync(report, ct);
        return new OperatorVoiceReportDetail(ForOperator(report), text?.Content, text?.OperatorNote);
    }

    public async Task<IssueResult<Stream>> ListenAsync(Guid operatorId, Guid id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await Reports(db).AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) is not { } report)
        {
            return NotFound(id);
        }

        Log(db, operatorId, OperatorActionKind.ListenVoiceReport, id);
        await db.SaveChangesAsync(ct);
        return await AudioAsync(report, ct);
    }

    /// <summary>
    /// Status, corpus mark and note. Closing deletes the recording and the text at once, so a closed report can't be
    /// reopened or noted on; its corpus mark can still change.
    /// </summary>
    public Task<IssueResult<OperatorVoiceReport>> UpdateAsync(Guid operatorId, Guid id, UpdateVoiceReportRequest request, CancellationToken ct) =>
        LockedAsync<IssueResult<OperatorVoiceReport>>(id, async (db, report, counts) =>
        {
            if (report is null)
            {
                return NotFound(id);
            }

            if (report.Status == VoiceReportStatus.Closed
                && (request.Note is not null || request.Status is VoiceReportStatus.New or VoiceReportStatus.Fixing))
            {
                return new IssueError("voice_report_closed", "This report is closed: its recording and text are deleted.");
            }

            if (request.Status == VoiceReportStatus.Closed)
            {
                await EraseAsync(db, report, VoiceReportDeletion.Operator, counts, ct);
            }
            else if (request.Note is { } note)
            {
                if (await ReadTextAsync(report, ct) is not { } text)
                {
                    return new IssueError("voice_report_no_text", "This report's text is missing, so the note can't be saved.");
                }

                await WriteTextAsync(report, text with { OperatorNote = Clean(note) }, ct);
            }

            report.CorpusCase = request.CorpusCase ?? report.CorpusCase;
            report.Status = request.Status ?? report.Status;
            Log(db, operatorId, OperatorActionKind.UpdateVoiceReport, id, request.Status?.ToString().ToLowerInvariant());
            return ForOperator(report);
        }, ct);

    /// <summary>For a report that can't be used, such as one with someone else's voice. False when there is none.</summary>
    public Task<bool> DeleteAsync(Guid operatorId, Guid id, CancellationToken ct) =>
        LockedAsync(id, async (db, report, counts) =>
        {
            if (report is null)
            {
                return false;
            }

            await EraseAsync(db, report, VoiceReportDeletion.Operator, counts, ct);
            db.VoiceReports.Remove(report);
            Log(db, operatorId, OperatorActionKind.DeleteVoiceReport, id);
            return true;
        }, ct);

    // ---------------------------------------------------------------- retention

    /// <summary>
    /// The hourly run: reports whose days are up, what a failed send or a database restore left behind, and consents
    /// past their own retention. One report that fails doesn't keep the others; the run then throws, so it is logged
    /// and tried again. Runs with the feature off too, or turning it off would keep what was sent. With object storage
    /// off the rows and consents still go; the objects are then swept as orphans once storage is back.
    /// </summary>
    internal async Task<int> PurgeAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var failures = new List<Exception>();
        var deleted = 0;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var purgeBefore = now.AddDays(-PurgeAfterDays);
        foreach (var id in await Reports(db).Where(r => r.CreatedAt <= purgeBefore).Select(r => r.Id).ToListAsync(ct))
        {
            await TryAsync(() => ExpireAsync(id, ct));
        }

        var consentsBefore = now.AddMonths(-ConsentRetentionMonths);
        await db.VoiceReportConsents.Where(c => c.DeletedAt < consentsBefore).ExecuteDeleteAsync(ct);
        if (!storage.Enabled)
        {
            if (deleted > 0)
            {
                LogObjectsLeft(logger, deleted);
            }

            return Done();
        }

        // A restored database brings back rows of deleted reports, objects can outlive a send that failed half-way, and
        // an erasure that failed after the recording leaves the text: a row missing any of its objects is finished off.
        var old = now - OrphanAge;
        var objects = await storage.ListAsync(Prefix, ct);
        var keys = objects.Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
        var open = await Reports(db).AsNoTracking().Where(r => r.Status != VoiceReportStatus.Closed)
            .Select(r => new { r.Id, r.WorkspaceId, r.CreatedAt, HasAudio = r.AudioSeconds != null }).ToListAsync(ct);
        foreach (var row in open.Where(r => r.CreatedAt < old
                     && (!keys.Contains(TextKey(r.WorkspaceId, r.Id)) || (r.HasAudio && !keys.Contains(AudioKey(r.WorkspaceId, r.Id))))))
        {
            await TryAsync(() => ExpireAsync(row.Id, ct));
        }

        var live = open.Select(r => (Guid?)r.Id).ToHashSet();
        foreach (var (key, _) in objects.Where(o => o.LastModified < old && !live.Contains(ReportId(o.Key))))
        {
            await TryAsync(async () =>
            {
                await storage.DeleteAsync(key, ct);
                return true;
            });
        }

        return Done();

        int Done() => failures.Count == 0 ? deleted : throw new AggregateException("Some voice reports couldn't be deleted", failures);

        async Task TryAsync(Func<Task<bool>> delete)
        {
            try
            {
                deleted += await delete() ? 1 : 0;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add(ex);
            }
        }
    }

    private Task<bool> ExpireAsync(Guid id, CancellationToken ct) => LockedAsync(id, async (db, report, counts) =>
    {
        if (report is null)
        {
            return false;
        }

        await EraseAsync(db, report, VoiceReportDeletion.Expired, counts, ct);
        db.VoiceReports.Remove(report);
        return true;
    }, ct);

    /// <summary>
    /// One email to Kupro's inbox when an unreviewed report has 7 days left: how many wait, nothing about them. Every
    /// waiting report is marked, so a steady trickle doesn't become an email a day.
    /// </summary>
    internal async Task RemindAsync(CancellationToken ct)
    {
        var dueBefore = clock.GetUtcNow().AddDays(ReminderDays - PurgeAfterDays);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var emails = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var waiting = Reports(db).Where(r => r.Status == VoiceReportStatus.New);
            if (beta.Value.OperatorEmail is not { Length: > 0 } to)
            {
                // Not marked: once the address is set, the next run sends the email. Logged in the hour a report
                // becomes due, not on every hourly run until it is deleted.
                var newlyDue = dueBefore - TimeSpan.FromHours(1);
                if (await waiting.AnyAsync(r => r.RemindedAt == null && r.CreatedAt <= dueBefore && r.CreatedAt > newlyDue, ct))
                {
                    LogNoOperatorEmail(logger, await waiting.CountAsync(ct));
                }

                return (List<OutboxMessage>)[];
            }

            if (!await waiting.AnyAsync(r => r.RemindedAt == null && r.CreatedAt <= dueBefore, ct))
            {
                return (List<OutboxMessage>)[];
            }

            // Zero when another instance marked them since the check.
            var now = clock.GetUtcNow();
            if (await waiting.Where(r => r.RemindedAt == null).ExecuteUpdateAsync(s => s.SetProperty(r => r.RemindedAt, now), ct) == 0)
            {
                return [];
            }

            var count = await waiting.CountAsync(ct);
            List<OutboxMessage> queued =
            [
                outbox.Add(db, new EmailMessage(to, $"Voice reports: {count} to review, the first goes within {ReminderDays} days",
                    $"""
                    {count} voice {(count == 1 ? "report is" : "reports are")} waiting for review. A report is deleted within {RetentionDays} days, reviewed or not.
                    {configuration["Api:PublicUrl"]?.TrimEnd('/')}/operator?view=voiceReports
                    """), EmailKinds.VoiceReportsWaiting),
            ];
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return queued;
        });
        await outbox.SendAsync(emails);
    }

    // ---------------------------------------------------------------- shared

    /// <summary>
    /// Runs a change to one report alone, so an operator's note can't be written back after the person deleted the
    /// report. Objects go before the row: if the commit fails, the sweep removes a row without its objects.
    /// </summary>
    /// <remarks>Deletions go in <c>counts</c> and are counted once the commit is through, so a retry counts them once.</remarks>
    private async Task<T> LockedAsync<T>(Guid id, Func<KuproDbContext, VoiceReport?, List<(VoiceReportTrigger, string)>, Task<T>> change,
        CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        List<(VoiceReportTrigger Trigger, string Outcome)> counts = [];
        var result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            counts.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"voice-report:" + id}, 0))", ct);
            var result = await change(db, await Reports(db).SingleOrDefaultAsync(r => r.Id == id, ct), counts);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return result;
        });
        foreach (var (trigger, outcome) in counts)
        {
            metrics.Count(trigger, outcome);
        }

        return result;
    }

    /// <summary>Deletes the recording and the text, and notes on the consent when and by whom. The row is the caller's.</summary>
    private async Task EraseAsync(KuproDbContext db, VoiceReport report, VoiceReportDeletion by, List<(VoiceReportTrigger, string)> counts,
        CancellationToken ct)
    {
        // Storage off: the objects can't be reached now; the sweep deletes them as orphans once it is back.
        if (storage.Enabled)
        {
            await storage.DeleteAsync(AudioKey(report), ct);
            await storage.DeleteAsync(TextKey(report), ct);
        }

        if (report.Status == VoiceReportStatus.Closed)
        {
            return;
        }

        var consent = await db.VoiceReportConsents.SingleAsync(c => c.Id == report.Id, ct);
        (consent.DeletedAt, consent.DeletedBy) = (clock.GetUtcNow(), by);
        counts.Add((report.Trigger, by switch
        {
            VoiceReportDeletion.Person => "withdrawn",
            VoiceReportDeletion.Operator => "closed",
            _ => "expired",
        }));
    }

    private async Task<IssueResult<Stream>> AudioAsync(VoiceReport report, CancellationToken ct) =>
        report.AudioSeconds is not null && await storage.OpenReadAsync(AudioKey(report), ct) is { } audio
            ? new IssueResult<Stream>(audio, null)
            : new IssueError("voice_report_no_audio", "This report has no recording, or it is deleted.");

    private Task WriteTextAsync(VoiceReport report, StoredText text, CancellationToken ct) =>
        storage.PutTextAsync(TextKey(report), JsonSerializer.Serialize(text, Json), "application/json", ct);

    private async Task<StoredText?> ReadTextAsync(VoiceReport report, CancellationToken ct)
    {
        await using var stream = report.Status == VoiceReportStatus.Closed ? null : await storage.OpenReadAsync(TextKey(report), ct);
        return stream is null ? null : await JsonSerializer.DeserializeAsync<StoredText>(stream, Json, ct);
    }

    private static IQueryable<VoiceReport> Reports(KuproDbContext db) => db.VoiceReports.IgnoreQueryFilters([KuproDbContext.TenantFilter]);

    private static string AudioKey(VoiceReport r) => AudioKey(r.WorkspaceId, r.Id);

    private static string AudioKey(Guid workspaceId, Guid id) => $"{Prefix}{workspaceId}/{id}.wav";

    private static string TextKey(VoiceReport r) => TextKey(r.WorkspaceId, r.Id);

    private static string TextKey(Guid workspaceId, Guid id) => $"{Prefix}{workspaceId}/{id}.json";

    /// <summary>The report an object belongs to; null for a key that isn't one of ours, which is then an orphan.</summary>
    private static Guid? ReportId(string key) => Guid.TryParse(Path.GetFileNameWithoutExtension(key), out var id) ? id : null;

    private static MyVoiceReport Mine(VoiceReport r, string workspace) =>
        new(r.Id, workspace, r.Trigger, r.Status, r.Language, r.AudioSeconds, r.CreatedAt, r.CreatedAt.AddDays(RetentionDays));

    private OperatorVoiceReport ForOperator(VoiceReport r) =>
        new(r.Id, r.Trigger, r.Status, r.Language, r.AudioSeconds, r.CorpusCase, r.CreatedAt, DaysLeft(r.CreatedAt));

    /// <summary>Until the job deletes it, not until the promise runs out.</summary>
    private int DaysLeft(DateTimeOffset createdAt) =>
        Math.Max(0, (int)(createdAt.AddDays(PurgeAfterDays) - clock.GetUtcNow()).TotalDays);

    private void Log(KuproDbContext db, Guid operatorId, OperatorActionKind kind, Guid id, string? what = null) => db.OperatorActions.Add(new OperatorAction
    {
        Id = Guid.CreateVersion7(),
        OperatorId = operatorId,
        Kind = kind,
        Note = what is null ? id.ToString() : $"{id}: {what}",
        At = clock.GetUtcNow(),
    });

    /// <summary>Trimmed, and null when nothing is left.</summary>
    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static (int Offset, int Take) Page(int? limit, string? cursor) =>
        (int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) ? offset : 0,
            Math.Clamp(limit ?? OperatorService.DefaultLimit, 1, OperatorService.MaxLimit));

    private static string Cursor(int offset) => offset.ToString(CultureInfo.InvariantCulture);

    private static IssueError ReportsOff(string why) => new("voice_reports_off", why);

    private static bool Defined(CreateVoiceReportRequest r) =>
        Enum.IsDefined(r.Trigger)
        && (r.Reading is not { } reading
            || (Enum.IsDefined(reading.Kind) && Enum.IsDefined(reading.Extractor)
                && (reading.Reason is not { } reason || Enum.IsDefined(reason))
                && (reading.View is not { } view || Enum.IsDefined(view))
                && (reading.Operations ?? []).All(o => Enum.IsDefined(o.Operation) && (o.Held ?? []).All(Enum.IsDefined))));

    private static IssueError NotFound(Guid id) => new("voice_report_not_found", $"No voice report {id}.");

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} voice reports wait for review and are about to be deleted: no Beta:OperatorEmail, so no email")]
    private static partial void LogNoOperatorEmail(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleted {Count} voice reports with object storage off: their objects go once storage is back")]
    private static partial void LogObjectsLeft(ILogger logger, int count);
}
