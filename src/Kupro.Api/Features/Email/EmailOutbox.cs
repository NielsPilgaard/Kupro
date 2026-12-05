using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using Kupro.Api.Data;
using Kupro.Api.Features.Attachments;
using Kupro.Api.Features.Imports;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Options;

namespace Kupro.Api.Features.Email;

/// <summary>
/// An email waiting to go out (ADR-025). Written in the same transaction as the change it is about, deleted once sent.
/// Kupro's mail queue, not workspace content: not tenant-owned and not in the workspace export.
/// </summary>
public sealed class OutboxEmail
{
    public Guid Id { get; set; }

    /// <summary>What the email is, e.g. <c>beta-invite</c>: for logs, metrics and finding dead ones.</summary>
    public string Kind { get; set; } = "";

    public string Recipient { get; set; } = "";
    public string Subject { get; set; } = "";

    /// <summary>Encrypted when <see cref="Encrypted"/>. Null once the email is given up.</summary>
    public string? Body { get; set; }

    public bool Encrypted { get; set; }

    // Database time (ADR-025 "Clock"): left unset here, the column defaults fill them in.
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset? DeadAt { get; set; }
}

/// <summary>The <see cref="OutboxEmail.Kind"/> of each email Kupro sends: the label on its metrics and logs.</summary>
public static class EmailKinds
{
    public const string WaitlistConfirm = "waitlist-confirm";
    public const string BetaInvite = "beta-invite";
    public const string MemberInvite = "member-invite";
    public const string AiBudgetWarning = "ai-budget-warning";
    public const string AiKeyRejected = "ai-key-rejected";
    public const string ImportDone = "import-done";
    public const string ImportSyncOff = "import-sync-off";
    public const string ExportReady = "export-ready";
    public const string HoursRequest = "hours-request";
    public const string HoursDecision = "hours-decision";
}

internal sealed class OutboxEmailConfiguration : IEntityTypeConfiguration<OutboxEmail>
{
    public void Configure(EntityTypeBuilder<OutboxEmail> builder)
    {
        builder.ToTable("email_outbox");
        builder.Property(e => e.Kind).HasMaxLength(40);
        builder.Property(e => e.Recipient).HasMaxLength(320);
        builder.Property(e => e.Subject).HasMaxLength(500);
        builder.Property(e => e.LastError).HasMaxLength(EmailOutbox.ErrorLength);
        builder.Property(e => e.CreatedAt).HasDefaultValueSql("now()");
        // A minute's grace: the request that wrote it sends it; the job only takes what that didn't.
        builder.Property(e => e.NextAttemptAt).HasDefaultValueSql("now() + interval '1 minute'");
        builder.HasIndex(e => e.NextAttemptAt).HasFilter("dead_at IS NULL");
        builder.HasIndex(e => e.DeadAt).HasFilter("dead_at IS NOT NULL");
    }
}

/// <summary>
/// Stages emails in the caller's transaction and sends them after the commit (ADR-025). A failed send stays queued
/// for <see cref="EmailOutboxJob"/>. Scoped, like the context factory it uses.
/// </summary>
public sealed partial class EmailOutbox(
    IDbContextFactory<KuproDbContext> dbFactory,
    IEmailSender sender,
    IDataProtectionProvider protection,
    [FromKeyedServices(ImportTokens.KeyStorage)] ObjectStorage keys,
    EmailMetrics metrics,
    ILogger<EmailOutbox> logger)
{
    public const int ErrorLength = 500;

    /// <summary>How long a claimed row is left to its sender: longer than MailKit's two-minute timeout.</summary>
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Adds the email to <paramref name="db"/>: it is written by the caller's <c>SaveChanges</c>, so it exists only if
    /// the change does. Pass the returned rows to <see cref="SendAsync"/> after the commit.
    /// </summary>
    public OutboxEmail Add(KuproDbContext db, EmailMessage message, string kind)
    {
        var id = Guid.CreateVersion7();
        var row = new OutboxEmail
        {
            Id = id,
            Kind = kind,
            Recipient = message.To,
            Subject = message.Subject,
            Body = keys.Enabled ? Protector(id).Protect(message.Body) : message.Body,
            Encrypted = keys.Enabled,
        };
        db.OutboxEmails.Add(row);
        return row;
    }

    /// <summary>
    /// Sends staged rows now, after their commit. Never throws: a failure stays on the row for the job. Ignores
    /// cancellation, since the change is committed; a row not committed yet is left to the job.
    /// </summary>
    public async Task SendAsync(IReadOnlyCollection<OutboxEmail> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }

        try
        {
            var ids = rows.Select(r => r.Id).ToArray();
            await using var db = await dbFactory.CreateDbContextAsync(CancellationToken.None);
            var claimed = await db.Database.SqlQuery<Claimed>($"""
                UPDATE email_outbox SET locked_until = now() + {Lease}, attempts = attempts + 1
                WHERE id = ANY({ids}) AND dead_at IS NULL AND (locked_until IS NULL OR locked_until < now())
                RETURNING id AS "Id", kind AS "Kind", recipient AS "Recipient", subject AS "Subject", body AS "Body",
                    encrypted AS "Encrypted", attempts AS "Attempts"
                """).ToListAsync(CancellationToken.None);
            foreach (var row in claimed)
            {
                await DeliverAsync(db, row, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            // The database itself failed: the rows are committed, so the job sends them.
            LogSendNowFailed(logger, ex);
        }
    }

    /// <summary>One pass of the job: claims up to <paramref name="max"/> due rows and sends them. Returns how many it sent.</summary>
    public async Task<int> SendDueAsync(int max, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var claimed = await db.Database.SqlQuery<Claimed>($"""
            UPDATE email_outbox SET locked_until = now() + {Lease}, attempts = attempts + 1
            WHERE id IN (
                SELECT id FROM email_outbox
                WHERE dead_at IS NULL AND next_attempt_at <= now() AND (locked_until IS NULL OR locked_until < now())
                ORDER BY next_attempt_at
                LIMIT {max}
                FOR UPDATE SKIP LOCKED)
            RETURNING id AS "Id", kind AS "Kind", recipient AS "Recipient", subject AS "Subject", body AS "Body",
                encrypted AS "Encrypted", attempts AS "Attempts"
            """).ToListAsync(ct);
        var sent = 0;
        foreach (var row in claimed)
        {
            // Once claimed, a row is finished even if the host is stopping: otherwise it waits out its lease.
            sent += await DeliverAsync(db, row, CancellationToken.None) ? 1 : 0;
        }

        return sent;
    }

    /// <summary>Deletes dead rows after 7 days and returns how many emails have waited over 5 minutes, for the gauge.</summary>
    public async Task<int> TidyAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.Database.ExecuteSqlAsync($"DELETE FROM email_outbox WHERE dead_at < now() - interval '7 days'", ct);
        return (await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM email_outbox WHERE dead_at IS NULL AND created_at < now() - interval '5 minutes'
            """).ToListAsync(ct))[0];
    }

    private async Task<bool> DeliverAsync(KuproDbContext db, Claimed row, CancellationToken ct)
    {
        string body;
        try
        {
            body = row.Encrypted ? Protector(row.Id).Unprotect(row.Body ?? "") : row.Body ?? "";
        }
        catch (CryptographicException ex)
        {
            // Its key is gone: no retry will read it.
            await FailAsync(db, row, ex, giveUp: true, ct);
            return false;
        }

        try
        {
            await sender.SendAsync(new EmailMessage(row.Recipient, row.Subject, body), ct);
        }
        catch (Exception ex)
        {
            await FailAsync(db, row, ex, giveUp: false, ct);
            return false;
        }

        await db.Database.ExecuteSqlAsync($"DELETE FROM email_outbox WHERE id = {row.Id}", ct);
        metrics.Sent(row.Kind);
        return true;
    }

    private async Task FailAsync(KuproDbContext db, Claimed row, Exception ex, bool giveUp, CancellationToken ct)
    {
        var error = $"{ex.GetType().Name}: {ex.Message}";
        error = error.Length > ErrorLength ? error[..ErrorLength] : error;
        // 1, 2, 4 … minutes, at most an hour apart; given up a day after it was written, and its body wiped.
        var dead = (await db.Database.SqlQuery<bool>($"""
            UPDATE email_outbox SET
                locked_until = NULL,
                last_error = {error},
                next_attempt_at = now() + make_interval(mins => LEAST(power(2, GREATEST(attempts - 1, 0)), 60)::int),
                dead_at = CASE WHEN {giveUp} OR created_at < now() - interval '1 day' THEN now() END,
                body = CASE WHEN {giveUp} OR created_at < now() - interval '1 day' THEN NULL ELSE body END
            WHERE id = {row.Id}
            RETURNING dead_at IS NOT NULL AS "Value"
            """).ToListAsync(ct)).SingleOrDefault();
        if (dead)
        {
            metrics.Dead(row.Kind);
            LogDead(logger, row.Kind, row.Id, row.Attempts, ex);
        }
        else
        {
            metrics.Failed(row.Kind);
            LogFailed(logger, row.Kind, row.Id, row.Attempts, ex);
        }
    }

    private IDataProtector Protector(Guid id) => protection.CreateProtector("Kupro.Email.Outbox", id.ToString());

    private sealed record Claimed(Guid Id, string Kind, string Recipient, string Subject, string? Body, bool Encrypted, int Attempts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Email {Kind} {Id} failed on attempt {Attempts}; it is retried")]
    private static partial void LogFailed(ILogger logger, string kind, Guid id, int attempts, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Email {Kind} {Id} given up after {Attempts} attempts")]
    private static partial void LogDead(ILogger logger, string kind, Guid id, int attempts, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sending queued emails right after the commit failed; the outbox job sends them")]
    private static partial void LogSendNowFailed(ILogger logger, Exception exception);
}

/// <summary>Retries what wasn't sent at once (ADR-025): every <see cref="EmailOptions.OutboxPollSeconds"/>, 0 for off.</summary>
public sealed partial class EmailOutboxJob(
    IServiceScopeFactory scopes, IOptions<EmailOptions> options, EmailMetrics metrics, ILogger<EmailOutboxJob> logger) : BackgroundService
{
    private const int Batch = 20;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.OutboxPollSeconds <= 0)
        {
            return;
        }

        // First run after one interval: at startup the database may still be migrating.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.OutboxPollSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var outbox = scope.ServiceProvider.GetRequiredService<EmailOutbox>();
                // A full batch means more are due: keep going.
                int claimed;
                do
                {
                    claimed = await outbox.SendDueAsync(Batch, stoppingToken);
                }
                while (claimed == Batch);

                metrics.Waiting = await outbox.TidyAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogPassFailed(logger, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Email outbox pass failed")]
    private static partial void LogPassFailed(ILogger logger, Exception exception);
}

/// <summary>Email for Grafana (ADR-025, ADR-014): sent, failed and dead by kind, and how many have waited. Singleton.</summary>
public sealed class EmailMetrics
{
    private readonly Counter<long> _sent;
    private readonly Counter<long> _failed;
    private readonly Counter<long> _dead;

    public EmailMetrics(IMeterFactory meters, IHostEnvironment environment)
    {
        var meter = meters.Create(environment.ApplicationName);
        _sent = meter.CreateCounter<long>("kupro.email.sent", "{email}", "Emails sent, by kind");
        _failed = meter.CreateCounter<long>("kupro.email.failed", "{email}", "Send attempts that failed and will be retried, by kind");
        _dead = meter.CreateCounter<long>("kupro.email.dead", "{email}", "Emails given up a day after they were written, by kind");
        meter.CreateObservableGauge("kupro.email.waiting", () => Waiting, "{email}", "Emails not sent within 5 minutes of being written");
    }

    /// <summary>Set by the outbox job each pass.</summary>
    public int Waiting { get; set; }

    public void Sent(string kind) => _sent.Add(1, new KeyValuePair<string, object?>("kind", kind));

    public void Failed(string kind) => _failed.Add(1, new KeyValuePair<string, object?>("kind", kind));

    public void Dead(string kind) => _dead.Add(1, new KeyValuePair<string, object?>("kind", kind));
}
