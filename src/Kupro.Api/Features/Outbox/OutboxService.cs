using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net.Sockets;
using System.Security.Cryptography;
using Kupro.Api.Data;
using Kupro.Api.Features.Attachments;
using Kupro.Api.Features.Imports;
using Kupro.Api.Features.Operators;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Options;

namespace Kupro.Api.Features.Outbox;

/// <summary>
/// Work that must happen after a commit and must not be lost, such as an email (ADR-025). Written in the same
/// transaction as the change it is about and deleted once handled. Kupro's own queue, not workspace content: not
/// tenant-owned and not in the workspace export.
/// </summary>
public sealed class OutboxMessage
{
    public Guid Id { get; set; }

    /// <summary>Which <see cref="IOutboxHandler"/> handles it, e.g. <c>email</c>.</summary>
    public string Type { get; set; } = "";

    /// <summary>What it is within its type, e.g. <c>beta-invite</c>: for logs, metrics and the operator's Outbox view.</summary>
    public string Kind { get; set; } = "";

    /// <summary>Who or where it goes, in plain text for the operator: an email address.</summary>
    public string Target { get; set; } = "";

    /// <summary>The subscription it was sent for, when that can end while this waits: ending it deletes this.</summary>
    public Guid? AboutId { get; set; }

    /// <summary>A line for the operator, in plain text: an email's subject.</summary>
    public string Summary { get; set; } = "";

    /// <summary>What the handler needs, as JSON. Encrypted when <see cref="Encrypted"/>.</summary>
    public string Payload { get; set; } = "";

    public bool Encrypted { get; set; }

    // Database time (ADR-025 "Clock"): left unset here, the column defaults fill them in.
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public OutboxFailure? Failure { get; set; }

    /// <summary>Given up: waits for an operator to retry or delete it, and is deleted 30 days after it was written.</summary>
    public DateTimeOffset? DeadAt { get; set; }
}

/// <summary>Why the last attempt failed, for the operator: whether a retry can help.</summary>
public enum OutboxFailure
{
    /// <summary>Couldn't reach the server, or it said "try later": a retry once it is back most likely works.</summary>
    Unavailable,

    /// <summary>Refused for good, e.g. the address doesn't exist: retrying won't help.</summary>
    Rejected,

    /// <summary>Its encryption key couldn't be found: gone, or not loaded yet. Retried like the others.</summary>
    Unreadable,

    Other,
}

/// <summary>Handles one <see cref="OutboxMessage.Type"/>. Throws to fail; the outbox retries.</summary>
public interface IOutboxHandler
{
    string Type { get; }

    /// <summary>
    /// Handles one row. Must stop when <paramref name="ct"/> is cancelled (after two minutes): the row's lease is five,
    /// and a handler still running after it can race a retry or an operator's delete of the same row.
    /// </summary>
    Task HandleAsync(string payload, CancellationToken ct);

    /// <summary>Sorts a failure for the operator. The default knows network errors; a handler adds what its transport says.</summary>
    OutboxFailure Classify(Exception exception) => OutboxService.ClassifyNetwork(exception);
}

/// <summary>What to stage: see <see cref="OutboxMessage"/> for the fields.</summary>
public sealed record OutboxItem(string Type, string Kind, string Target, string Summary, string Payload);

internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("outbox");
        builder.Property(m => m.Type).HasMaxLength(40);
        builder.Property(m => m.Kind).HasMaxLength(40);
        builder.Property(m => m.Target).HasMaxLength(320);
        builder.Property(m => m.Summary).HasMaxLength(500);
        builder.Property(m => m.LastError).HasMaxLength(OutboxService.ErrorLength);
        builder.Property(m => m.Failure).HasConversion<string>().HasMaxLength(16);
        builder.Property(m => m.CreatedAt).HasDefaultValueSql("now()");
        // A minute's grace: the request that wrote it handles it; the job only takes what that didn't.
        builder.Property(m => m.NextAttemptAt).HasDefaultValueSql("now() + interval '1 minute'");
        builder.HasIndex(m => m.NextAttemptAt).HasFilter("dead_at IS NULL");
        builder.HasIndex(m => m.DeadAt).HasFilter("dead_at IS NOT NULL");
        builder.HasIndex(m => m.CreatedAt);
    }
}

/// <summary>
/// Stages messages in the caller's transaction and handles them after the commit (ADR-025). A failure stays queued for
/// <see cref="OutboxJob"/>; one still failing a day later waits for an operator. Scoped, like the context factory.
/// </summary>
public sealed partial class OutboxService(
    IDbContextFactory<KuproDbContext> dbFactory,
    IEnumerable<IOutboxHandler> handlers,
    IDataProtectionProvider protection,
    [FromKeyedServices(ImportTokens.KeyStorage)] ObjectStorage keys,
    OutboxMetrics metrics,
    TimeProvider clock,
    ILogger<OutboxService> logger)
{
    public const int ErrorLength = 500;

    /// <summary>The most an operator retries or deletes in one call.</summary>
    public const int MaxBatch = 100;

    /// <summary>How long any row is kept, handled or not: the privacy policy's limit.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    /// <summary>How long a claimed row is left to its handler: longer than MailKit's two-minute timeout.</summary>
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    // A handler gets well under the lease, so no one else can claim or delete a row while it is still being handled.
    private static readonly TimeSpan HandlerDeadline = TimeSpan.FromMinutes(2);

    private readonly Dictionary<string, IOutboxHandler> _handlers = handlers.ToDictionary(h => h.Type, StringComparer.Ordinal);

    /// <summary>
    /// Adds the message to <paramref name="db"/>: it is written by the caller's <c>SaveChanges</c>, so it exists only if
    /// the change does. Pass the returned rows to <see cref="SendAsync"/> after the commit.
    /// </summary>
    public OutboxMessage Add(KuproDbContext db, OutboxItem item)
    {
        var id = Guid.CreateVersion7();
        var row = new OutboxMessage
        {
            Id = id,
            Type = item.Type,
            Kind = item.Kind,
            Target = item.Target,
            Summary = item.Summary.Length > 500 ? item.Summary[..500] : item.Summary,
            Payload = keys.Enabled ? Protector(id).Protect(item.Payload) : item.Payload,
            Encrypted = keys.Enabled,
        };
        db.OutboxMessages.Add(row);
        return row;
    }

    /// <summary>
    /// Drops rows staged in <paramref name="db"/> and not saved yet: call it before a recovery save after a failed one,
    /// so an email about the change that failed isn't committed with the failure.
    /// </summary>
    public static void DiscardStaged(KuproDbContext db)
    {
        foreach (var entry in db.ChangeTracker.Entries<OutboxMessage>().Where(e => e.State == EntityState.Added).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    /// <summary>
    /// Handles staged rows now, after their commit. Never throws: a failure stays on the row for the job. Ignores
    /// cancellation, since the change is committed; a row not committed yet is left to the job.
    /// </summary>
    public async Task SendAsync(IReadOnlyCollection<OutboxMessage> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }

        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(CancellationToken.None);
            // One at a time, each claimed just before it is handled, so a slow send never eats a later row's lease.
            foreach (var id in rows.Select(r => r.Id).Distinct())
            {
                if (await ClaimAsync(db, $"""
                        UPDATE outbox SET locked_until = now() + {Lease}, attempts = attempts + 1
                        WHERE id = {id} AND dead_at IS NULL AND (locked_until IS NULL OR locked_until < now())
                        RETURNING id AS "Id", type AS "Type", kind AS "Kind", payload AS "Payload", encrypted AS "Encrypted", attempts AS "Attempts"
                        """, CancellationToken.None) is { } row)
                {
                    await DeliverAsync(db, row, retrying: false, CancellationToken.None);
                }
            }
        }
        catch (Exception ex)
        {
            // The database itself failed: the rows are committed, so the job handles them.
            LogSendNowFailed(logger, ex);
        }
    }

    /// <summary>One pass of the job: claims up to <paramref name="max"/> due rows and handles them. Returns how many it claimed.</summary>
    public async Task<int> SendDueAsync(int max, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var claimed = 0;
        // One at a time, each claimed just before it is handled, so a slow send never eats a later row's lease.
        while (claimed < max && !ct.IsCancellationRequested && await ClaimAsync(db, $"""
                   UPDATE outbox SET locked_until = now() + {Lease}, attempts = attempts + 1
                   WHERE id = (
                       SELECT id FROM outbox
                       WHERE dead_at IS NULL AND next_attempt_at <= now() AND (locked_until IS NULL OR locked_until < now())
                       ORDER BY next_attempt_at
                       LIMIT 1
                       FOR UPDATE SKIP LOCKED)
                   RETURNING id AS "Id", type AS "Type", kind AS "Kind", payload AS "Payload", encrypted AS "Encrypted", attempts AS "Attempts"
                   """, ct) is { } row)
        {
            claimed++;
            // Once claimed, a row is finished even if the host is stopping: otherwise it waits out its lease.
            await DeliverAsync(db, row, retrying: false, CancellationToken.None);
        }

        return claimed;
    }

    /// <summary>
    /// Deletes every row written over 30 days ago, handled or not (the privacy policy's limit), and counts what is
    /// waiting: rows not handled within 5 minutes, and dead rows waiting for an operator. For the gauges.
    /// </summary>
    public async Task<(int Waiting, int Dead)> TidyAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.Database.ExecuteSqlAsync($"DELETE FROM outbox WHERE created_at < now() - interval '30 days'", ct);
        var counts = await db.Database.SqlQuery<Counts>($"""
            SELECT count(*) FILTER (WHERE dead_at IS NULL AND created_at < now() - interval '5 minutes')::int AS "Waiting",
                count(*) FILTER (WHERE dead_at IS NOT NULL)::int AS "Dead"
            FROM outbox
            """).ToListAsync(ct);
        return (counts[0].Waiting, counts[0].Dead);
    }

    /// <summary>The messages Kupro gave up on, newest first, for the operator. Metadata only, never the payload.</summary>
    public async Task<OutboxDeadPage> ListDeadAsync(OutboxFailure? failure, int? limit, string? cursor, CancellationToken ct)
    {
        var (offset, take) = OperatorService.Page(limit, cursor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var dead = db.OutboxMessages.AsNoTracking().Where(m => m.DeadAt != null);
        var total = await dead.CountAsync(ct);
        var retrying = await db.OutboxMessages.CountAsync(m => m.DeadAt == null && m.Attempts > 0, ct);
        if (failure is { } f)
        {
            dead = dead.Where(m => m.Failure == f);
        }

        var matching = await dead.CountAsync(ct);
        var rows = await dead.OrderByDescending(m => m.DeadAt).ThenByDescending(m => m.Id).Skip(offset).Take(take)
            .Select(m => new { m.Id, m.Type, m.Kind, m.Target, m.Summary, m.Failure, m.LastError, m.Attempts, m.CreatedAt, m.DeadAt })
            .ToListAsync(ct);
        var items = rows.Select(m => new OutboxDeadMessage(m.Id, m.Type, m.Kind, m.Target, m.Summary, m.Failure ?? OutboxFailure.Other,
            m.LastError, m.Attempts, m.CreatedAt, m.DeadAt!.Value, m.CreatedAt.Add(Retention))).ToList();
        return new OutboxDeadPage(items, total, retrying, OperatorService.Next(offset, take, matching));
    }

    /// <summary>
    /// An operator handles given-up messages now. A sent one is deleted; one that fails again stays given up with the
    /// new error. Rows that aren't given up, or that another call holds, are skipped. Each is in the operator log.
    /// </summary>
    public async Task<OutboxRetried> RetryAsync(Guid operatorId, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Distinct().ToArray();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var outcomes = new List<OutboxRetryOutcome>();
        foreach (var id in distinct)
        {
            // Claimed just before it is sent, so a slow send never eats a later row's lease.
            if (await ClaimAsync(db, $"""
                    UPDATE outbox SET locked_until = now() + {Lease}, attempts = attempts + 1
                    WHERE id = {id} AND dead_at IS NOT NULL AND (locked_until IS NULL OR locked_until < now())
                    RETURNING id AS "Id", type AS "Type", kind AS "Kind", payload AS "Payload", encrypted AS "Encrypted", attempts AS "Attempts"
                    """, ct) is not { } row)
            {
                continue;
            }

            // Logged before the send, so a crash after it still leaves the retry in the log; the outcome follows.
            var action = Action(operatorId, OperatorActionKind.RetryOutbox, $"{row.Kind}: retrying");
            db.OperatorActions.Add(action);
            await db.SaveChangesAsync(CancellationToken.None);
            // Claimed: finished even if the operator's request is cancelled, or the row waits out its lease.
            var outcome = await DeliverAsync(db, row, retrying: true, CancellationToken.None);
            outcomes.Add(outcome);
            action.Note = outcome.Sent ? $"{row.Kind}: sent" : $"{row.Kind}: failed again ({outcome.Failure})";
            await db.SaveChangesAsync(CancellationToken.None);
        }

        return new OutboxRetried(outcomes, distinct.Length - outcomes.Count);
    }

    /// <summary>An operator deletes given-up messages: they are never sent. Each is in the operator log.</summary>
    public async Task<OutboxDeleted> DeleteAsync(Guid operatorId, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Distinct().ToArray();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var kinds = await db.Database.SqlQuery<string>($"""
                DELETE FROM outbox
                WHERE id = ANY({distinct}) AND dead_at IS NOT NULL AND (locked_until IS NULL OR locked_until < now())
                RETURNING kind AS "Value"
                """).ToListAsync(ct);
            db.OperatorActions.AddRange(kinds.Select(k => Action(operatorId, OperatorActionKind.DeleteOutbox, k)));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new OutboxDeleted(kinds.Count, distinct.Length - kinds.Count);
        });
    }

    private static async Task<Claimed?> ClaimAsync(KuproDbContext db, FormattableString claim, CancellationToken ct) =>
        (await db.Database.SqlQuery<Claimed>(claim).ToListAsync(ct)).SingleOrDefault();

    /// <summary>Network errors and timeouts: the server wasn't there. Everything else is <see cref="OutboxFailure.Other"/>.</summary>
    internal static OutboxFailure ClassifyNetwork(Exception exception) => exception switch
    {
        SocketException or IOException or TimeoutException or OperationCanceledException or HttpRequestException => OutboxFailure.Unavailable,
        _ => OutboxFailure.Other,
    };

    private OperatorAction Action(Guid operatorId, OperatorActionKind kind, string note) =>
        new() { Id = Guid.CreateVersion7(), OperatorId = operatorId, Kind = kind, Note = note, At = clock.GetUtcNow() };

    private async Task<OutboxRetryOutcome> DeliverAsync(KuproDbContext db, Claimed row, bool retrying, CancellationToken ct)
    {
        if (!_handlers.TryGetValue(row.Type, out var handler))
        {
            // Written by a newer release during a rollback: left for it, as a failure, until it comes back.
            return await FailAsync(db, row, new InvalidOperationException($"No handler for outbox type '{row.Type}'"),
                OutboxFailure.Other, retrying, ct);
        }

        string payload;
        try
        {
            payload = row.Encrypted ? Protector(row.Id).Unprotect(row.Payload) : row.Payload;
        }
        catch (CryptographicException ex)
        {
            // Its key is missing: gone for good, or not loaded yet (a key ring that failed to load). Retried like any
            // failure, so a passing key problem heals itself; an operator deletes one whose key is really gone.
            return await FailAsync(db, row, ex, OutboxFailure.Unreadable, retrying, ct);
        }

        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(HandlerDeadline);
            await handler.HandleAsync(payload, deadline.Token);
        }
        catch (Exception ex)
        {
            return await FailAsync(db, row, ex, handler.Classify(ex), retrying, ct);
        }

        await db.Database.ExecuteSqlAsync($"DELETE FROM outbox WHERE id = {row.Id}", ct);
        metrics.Sent(row.Type, row.Kind);
        return new OutboxRetryOutcome(row.Id, true, null, null);
    }

    private async Task<OutboxRetryOutcome> FailAsync(
        KuproDbContext db, Claimed row, Exception ex, OutboxFailure failure, bool retrying, CancellationToken ct)
    {
        var error = $"{ex.GetType().Name}: {ex.Message}";
        error = error.Length > ErrorLength ? error[..ErrorLength] : error;
        var failureName = failure.ToString();
        // 1, 2, 4 … minutes, at most an hour apart; given up a day after it was written. A given-up row stays given up.
        var newlyDead = (await db.Database.SqlQuery<bool>($"""
            UPDATE outbox SET
                locked_until = NULL,
                last_error = {error},
                failure = {failureName},
                next_attempt_at = now() + make_interval(mins => LEAST(power(2, GREATEST(attempts - 1, 0)), 60)::int),
                dead_at = CASE
                    WHEN dead_at IS NOT NULL THEN dead_at
                    WHEN created_at < now() - interval '1 day' THEN now() END
            WHERE id = {row.Id}
            RETURNING NOT {retrying} AND dead_at IS NOT NULL AS "Value"
            """).ToListAsync(ct)).SingleOrDefault();
        if (newlyDead)
        {
            metrics.GivenUp(row.Type, row.Kind);
            LogGivenUp(logger, row.Type, row.Kind, row.Id, row.Attempts, ex);
        }
        else
        {
            metrics.Failed(row.Type, row.Kind);
            LogFailed(logger, row.Type, row.Kind, row.Id, row.Attempts, ex);
        }

        return new OutboxRetryOutcome(row.Id, false, failure, error);
    }

    private IDataProtector Protector(Guid id) => protection.CreateProtector("Kupro.Outbox", id.ToString());

    private sealed record Claimed(Guid Id, string Type, string Kind, string Payload, bool Encrypted, int Attempts);

    private sealed record Counts(int Waiting, int Dead);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox {Type} {Kind} {Id} failed on attempt {Attempts}")]
    private static partial void LogFailed(ILogger logger, string type, string kind, Guid id, int attempts, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox {Type} {Kind} {Id} given up after {Attempts} attempts; an operator can retry or delete it")]
    private static partial void LogGivenUp(ILogger logger, string type, string kind, Guid id, int attempts, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Handling outbox messages right after the commit failed; the outbox job handles them")]
    private static partial void LogSendNowFailed(ILogger logger, Exception exception);
}

/// <summary>Configuration section <c>Outbox</c>.</summary>
public sealed class OutboxOptions
{
    public const string Section = "Outbox";

    /// <summary>How often the job handles what wasn't handled at once (ADR-025). 0 turns the job off (tests).</summary>
    public int PollSeconds { get; set; } = 30;
}

/// <summary>Retries what wasn't handled at once (ADR-025): every <see cref="OutboxOptions.PollSeconds"/>, 0 for off.</summary>
public sealed partial class OutboxJob(
    IServiceScopeFactory scopes, IOptions<OutboxOptions> options, OutboxMetrics metrics, ILogger<OutboxJob> logger) : BackgroundService
{
    private const int Batch = 20;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.PollSeconds <= 0)
        {
            return;
        }

        // First run after one interval: at startup the database may still be migrating.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.PollSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var outbox = scope.ServiceProvider.GetRequiredService<OutboxService>();
                // Counted before the drain too, so a slow drain (an outage) can't hold the gauges and alerts back.
                (metrics.Waiting, metrics.Dead) = await outbox.TidyAsync(stoppingToken);
                // A full batch means more are due: keep going. Counted after every batch, so a long drain keeps the
                // gauges current.
                int claimed;
                do
                {
                    claimed = await outbox.SendDueAsync(Batch, stoppingToken);
                    (metrics.Waiting, metrics.Dead) = await outbox.TidyAsync(stoppingToken);
                }
                while (claimed == Batch);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogPassFailed(logger, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox pass failed")]
    private static partial void LogPassFailed(ILogger logger, Exception exception);
}

/// <summary>The outbox for Grafana (ADR-025, ADR-014): sent, failed and given up by type and kind; waiting and dead now. Singleton.</summary>
public sealed class OutboxMetrics
{
    private readonly Counter<long> _sent;
    private readonly Counter<long> _failed;
    private readonly Counter<long> _givenUp;

    public OutboxMetrics(IMeterFactory meters, IHostEnvironment environment)
    {
        var meter = meters.Create(environment.ApplicationName);
        _sent = meter.CreateCounter<long>("kupro.outbox.sent", "{message}", "Outbox messages handled, by type and kind");
        _failed = meter.CreateCounter<long>("kupro.outbox.failed", "{message}", "Attempts that failed, by type and kind");
        _givenUp = meter.CreateCounter<long>("kupro.outbox.given_up", "{message}", "Messages given up a day after they were written, by type and kind");
        meter.CreateObservableGauge("kupro.outbox.waiting", () => Waiting, "{message}", "Messages not handled within 5 minutes of being written");
        meter.CreateObservableGauge("kupro.outbox.dead", () => Dead, "{message}", "Given-up messages waiting for an operator to retry or delete them");
    }

    /// <summary>Set by the outbox job each pass.</summary>
    public int Waiting { get; set; }

    /// <summary>Set by the outbox job each pass.</summary>
    public int Dead { get; set; }

    public void Sent(string type, string kind) => _sent.Add(1, Tags(type, kind));

    public void Failed(string type, string kind) => _failed.Add(1, Tags(type, kind));

    public void GivenUp(string type, string kind) => _givenUp.Add(1, Tags(type, kind));

    private static TagList Tags(string type, string kind) => new() { { "type", type }, { "kind", kind } };
}

public static class OutboxSetup
{
    /// <summary>The outbox, its job and metrics. Each feature that queues work registers its <see cref="IOutboxHandler"/>.</summary>
    public static IHostApplicationBuilder AddKuproOutbox(this IHostApplicationBuilder builder)
    {
        builder.Services.Configure<OutboxOptions>(builder.Configuration.GetSection(OutboxOptions.Section));
        builder.Services.AddScoped<OutboxService>();
        builder.Services.AddSingleton<OutboxMetrics>();
        builder.Services.AddHostedService<OutboxJob>();
        return builder;
    }
}
