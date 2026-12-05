using System.Collections.Concurrent;
using Kupro.Api.Data;
using Kupro.Api.Features.Email;
using Kupro.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kupro.Tests.Features;

/// <summary>
/// The email outbox (ADR-025): written with the change, sent after the commit, retried by the job, sent once. Each test
/// mails its own address, since other test classes' queued emails share the table.
/// </summary>
public sealed class EmailOutboxTests : ApiTestBase
{
    private readonly ScriptedSender _sender = new();
    private readonly WebApplicationFactory<Program> _app;

    public EmailOutboxTests(PostgresFixture postgres) : base(postgres)
    {
        _app = Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IEmailSender>(_sender)));
    }

    public override async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await base.DisposeAsync();
    }

    [Fact]
    public async Task An_email_is_written_only_if_its_change_commits_and_is_gone_once_sent()
    {
        var rolledBack = Address();
        var committed = Address();
        await using var scope = _app.Services.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<EmailOutbox>();
        await using var db = await DbAsync(scope);

        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(Ct);
            outbox.Add(db, new EmailMessage(rolledBack, "Never", "Rolled back"), EmailKinds.MemberInvite);
            await db.SaveChangesAsync(Ct);
            await tx.RollbackAsync(Ct);
        });

        db.ChangeTracker.Clear();
        var row = outbox.Add(db, new EmailMessage(committed, "Welcome", "Hej Søren, velkommen"), EmailKinds.MemberInvite);
        await db.SaveChangesAsync(Ct);
        (await RowAsync(committed)).ShouldNotBeNull().Body.ShouldBe("Hej Søren, velkommen", "no key storage here: kept as written");

        await outbox.SendAsync([row]);

        (await CountAsync(rolledBack)).ShouldBe(0);
        _sender.To(rolledBack).ShouldBeEmpty();
        _sender.To(committed).ShouldHaveSingleItem().Body.ShouldBe("Hej Søren, velkommen");
        (await CountAsync(committed)).ShouldBe(0);
    }

    [Fact]
    public async Task A_row_not_committed_yet_is_left_to_the_job()
    {
        var to = Address();
        await using var scope = _app.Services.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<EmailOutbox>();
        await using var db = await DbAsync(scope);
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(Ct);
            var row = outbox.Add(db, new EmailMessage(to, "Early", "Sent before its commit"), EmailKinds.ExportReady);
            await db.SaveChangesAsync(Ct);

            // Another connection can't see it yet, so the send finds nothing to claim and doesn't wait for the lock.
            await outbox.SendAsync([row]).WaitAsync(TimeSpan.FromSeconds(10), Ct);
            await tx.CommitAsync(Ct);
        });

        _sender.To(to).ShouldBeEmpty();
        var queued = (await RowAsync(to)).ShouldNotBeNull();
        (queued.Attempts, queued.LockedUntil).ShouldBe((0, null));
        queued.NextAttemptAt.ShouldBeGreaterThan(queued.CreatedAt, "a minute's grace before the job takes it");
    }

    [Fact]
    public async Task A_failed_send_stays_queued_and_the_job_sends_it_once()
    {
        var to = Address();
        _sender.FailTimes(to, 1);
        await using var scope = _app.Services.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<EmailOutbox>();
        var row = await QueueAsync(scope, outbox, to);

        await outbox.SendAsync([row]);

        _sender.To(to).ShouldBeEmpty();
        var failed = (await RowAsync(to)).ShouldNotBeNull();
        (failed.Attempts, failed.LockedUntil, failed.DeadAt).ShouldBe((1, null, null));
        failed.LastError.ShouldBe("IOException: SMTP is down");
        failed.NextAttemptAt.ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddSeconds(30), "1 minute after the first failure");

        // Not due yet: the job leaves it.
        await outbox.SendDueAsync(100, Ct);
        _sender.To(to).ShouldBeEmpty();

        await DueNowAsync(to);
        await outbox.SendDueAsync(100, Ct);
        await outbox.SendDueAsync(100, Ct);

        _sender.To(to).ShouldHaveSingleItem().Subject.ShouldBe("Queued");
        (await CountAsync(to)).ShouldBe(0);
    }

    [Fact]
    public async Task Two_senders_claiming_one_row_send_it_once()
    {
        var to = Address();
        var gate = _sender.Hold(to);
        await using var scope = _app.Services.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<EmailOutbox>();
        var row = await QueueAsync(scope, outbox, to);
        await DueNowAsync(to);

        // The request's send holds the row's lease while SMTP is slow; the job and a second send find it taken.
        var first = outbox.SendAsync([row]);
        await _sender.Started(to).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await outbox.SendDueAsync(100, Ct);
        await outbox.SendAsync([row]);
        gate.SetResult();
        await first;

        _sender.To(to).ShouldHaveSingleItem();
        (await CountAsync(to)).ShouldBe(0);
    }

    [Fact]
    public async Task One_still_failing_a_day_after_it_was_written_is_given_up_without_its_body_and_deleted_after_a_week()
    {
        var to = Address();
        _sender.FailTimes(to, int.MaxValue);
        await using var scope = _app.Services.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<EmailOutbox>();
        await QueueAsync(scope, outbox, to);
        await SqlAsync(to, "UPDATE email_outbox SET created_at = now() - interval '25 hours', next_attempt_at = now(), attempts = 12 WHERE recipient = {0}");

        await outbox.SendDueAsync(100, Ct);

        var dead = (await RowAsync(to)).ShouldNotBeNull();
        dead.DeadAt.ShouldNotBeNull();
        dead.Body.ShouldBeNull();
        (dead.Attempts, dead.Subject, dead.Kind).ShouldBe((13, "Queued", EmailKinds.HoursDecision));
        await DueNowAsync(to);
        await outbox.SendDueAsync(100, Ct);
        _sender.Attempts(to).ShouldBe(1, "a dead row isn't tried again");

        await outbox.TidyAsync(Ct);
        (await CountAsync(to)).ShouldBe(1, "kept for a week");
        await SqlAsync(to, "UPDATE email_outbox SET dead_at = now() - interval '8 days' WHERE recipient = {0}");
        await outbox.TidyAsync(Ct);
        (await CountAsync(to)).ShouldBe(0);
    }

    private static string Address() => $"{Guid.NewGuid():N}@outbox.test";

    private static async Task<KuproDbContext> DbAsync(AsyncServiceScope scope) =>
        await scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>().CreateDbContextAsync(Ct);

    private static async Task<OutboxEmail> QueueAsync(AsyncServiceScope scope, EmailOutbox outbox, string to)
    {
        await using var db = await DbAsync(scope);
        var row = outbox.Add(db, new EmailMessage(to, "Queued", "Kupro added 2 AI hours"), EmailKinds.HoursDecision);
        await db.SaveChangesAsync(Ct);
        return row;
    }

    private async Task<OutboxEmail?> RowAsync(string to)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        await using var db = await DbAsync(scope);
        return await db.OutboxEmails.AsNoTracking().SingleOrDefaultAsync(e => e.Recipient == to, Ct);
    }

    private async Task<int> CountAsync(string to)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        await using var db = await DbAsync(scope);
        return await db.OutboxEmails.CountAsync(e => e.Recipient == to, Ct);
    }

    private Task DueNowAsync(string to) => SqlAsync(to, "UPDATE email_outbox SET next_attempt_at = now() WHERE recipient = {0}");

    private async Task SqlAsync(string to, string sql)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        await using var db = await DbAsync(scope);
        await db.Database.ExecuteSqlRawAsync(sql, [to], Ct);
    }

    /// <summary>Records what it sends; can fail or hold a recipient's emails.</summary>
    private sealed class ScriptedSender : IEmailSender
    {
        private readonly ConcurrentQueue<EmailMessage> _sent = new();
        private readonly ConcurrentDictionary<string, int> _failures = new();
        private readonly ConcurrentDictionary<string, int> _attempts = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _holds = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _started = new();

        public IReadOnlyList<EmailMessage> To(string to) => [.. _sent.Where(m => m.To == to)];

        public int Attempts(string to) => _attempts.GetValueOrDefault(to);

        public void FailTimes(string to, int times) => _failures[to] = times;

        public TaskCompletionSource Hold(string to) =>
            _holds[to] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started(string to) => Signal(to).Task;

        public async Task SendAsync(EmailMessage message, CancellationToken ct)
        {
            _attempts.AddOrUpdate(message.To, 1, (_, n) => n + 1);
            Signal(message.To).TrySetResult();
            if (_holds.TryGetValue(message.To, out var hold))
            {
                await hold.Task;
            }

            if (_failures.TryGetValue(message.To, out var left) && left > 0)
            {
                _failures[message.To] = left - 1;
                throw new IOException("SMTP is down");
            }

            _sent.Enqueue(message);
        }

        private TaskCompletionSource Signal(string to) =>
            _started.GetOrAdd(to, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }
}

/// <summary>With key storage, as in production: the body is encrypted in the table and sent as written (ADR-025).</summary>
[Collection(nameof(StorageTests))]
public sealed class EmailOutboxEncryptionTests(PostgresFixture postgres, StorageFixture storage)
    : ApiTestBase(postgres, new Dictionary<string, string?>(storage.Settings.Where(s => s.Key.StartsWith("KeyStorage:", StringComparison.Ordinal)))),
        IClassFixture<StorageFixture>
{
    [Fact]
    public async Task A_queued_body_is_encrypted_at_rest_and_sent_as_written()
    {
        var to = $"{Guid.NewGuid():N}@outbox.test";
        const string Body = "Accept your invite: https://kupro.test/beta/accept#secret-token";
        var sent = new ConcurrentQueue<EmailMessage>();
        await using var app = Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IEmailSender>(new Recording(sent))));
        await using var scope = app.Services.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<EmailOutbox>();
        OutboxEmail row;
        await using (var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>().CreateDbContextAsync(Ct))
        {
            row = outbox.Add(db, new EmailMessage(to, "Your invite", Body), EmailKinds.BetaInvite);
            await db.SaveChangesAsync(Ct);
            var stored = await db.OutboxEmails.AsNoTracking().SingleAsync(e => e.Recipient == to, Ct);
            stored.Encrypted.ShouldBeTrue();
            stored.Body.ShouldNotBeNull().ShouldNotContain("secret-token");
        }

        await outbox.SendAsync([row]);

        sent.Where(m => m.To == to).ShouldHaveSingleItem().Body.ShouldBe(Body);
    }

    private sealed class Recording(ConcurrentQueue<EmailMessage> sent) : IEmailSender
    {
        public Task SendAsync(EmailMessage message, CancellationToken ct)
        {
            sent.Enqueue(message);
            return Task.CompletedTask;
        }
    }
}
