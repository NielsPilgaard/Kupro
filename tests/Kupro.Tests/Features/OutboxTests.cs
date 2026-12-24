using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using Kupro.Api.Data;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Operators;
using Kupro.Api.Features.Outbox;
using Kupro.Tests.Infrastructure;
using MailKit.Net.Smtp;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kupro.Tests.Features;

/// <summary>
/// The outbox (ADR-025), through its email handler: written with the change, sent after the commit, retried by the job,
/// sent once, given up after a day for an operator to retry or delete. Each test mails its own address, since other
/// test classes' queued messages share the table. Runs alone: its job passes send every due row, other classes' too.
/// </summary>
[Collection(nameof(OutboxRunsAlone))]
public sealed class OutboxTests : ApiTestBase
{
    private readonly ScriptedSender _sender = new();
    private readonly WebApplicationFactory<Program> _app;

    public OutboxTests(PostgresFixture postgres) : base(postgres)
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
        var stored = (await RowAsync(committed)).ShouldNotBeNull();
        (stored.Type, stored.Kind, stored.Summary).ShouldBe((EmailOutboxHandler.Type, EmailKinds.MemberInvite, "Welcome"));
        stored.Payload.ShouldContain("Hej Søren, velkommen", Case.Sensitive, "no key storage here: kept as written");

        await outbox.SendAsync([row]);

        (await CountAsync(rolledBack)).ShouldBe(0);
        _sender.To(rolledBack).ShouldBeEmpty();
        _sender.To(committed).ShouldHaveSingleItem().ShouldBe(new EmailMessage(committed, "Welcome", "Hej Søren, velkommen"));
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
        var row = await QueueAsync(scope, to);

        await scope.ServiceProvider.GetRequiredService<EmailOutbox>().SendAsync([row]);

        _sender.To(to).ShouldBeEmpty();
        var failed = (await RowAsync(to)).ShouldNotBeNull();
        (failed.Attempts, failed.LockedUntil, failed.DeadAt, failed.Failure).ShouldBe((1, null, null, OutboxFailure.Unavailable));
        failed.LastError.ShouldBe("IOException: SMTP is down");
        failed.NextAttemptAt.ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddSeconds(30), "1 minute after the first failure");

        // Not due yet: the job leaves it.
        var job = scope.ServiceProvider.GetRequiredService<OutboxService>();
        await job.SendDueAsync(100, Ct);
        _sender.To(to).ShouldBeEmpty();

        await DueNowAsync(to);
        await job.SendDueAsync(100, Ct);
        await job.SendDueAsync(100, Ct);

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
        var row = await QueueAsync(scope, to);
        await DueNowAsync(to);

        // The request's send holds the row's lease while SMTP is slow; the job and a second send find it taken.
        var first = outbox.SendAsync([row]);
        await _sender.Started(to).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await scope.ServiceProvider.GetRequiredService<OutboxService>().SendDueAsync(100, Ct);
        await outbox.SendAsync([row]);
        gate.SetResult();
        await first;

        _sender.To(to).ShouldHaveSingleItem();
        (await CountAsync(to)).ShouldBe(0);
    }

    [Fact]
    public async Task One_still_failing_a_day_later_is_given_up_with_its_email_and_waits_for_an_operator()
    {
        var to = Address();
        _sender.FailTimes(to, int.MaxValue);
        await using var scope = _app.Services.CreateAsyncScope();
        var job = scope.ServiceProvider.GetRequiredService<OutboxService>();
        var id = (await QueueAsync(scope, to)).Id;
        await SqlAsync(to, "UPDATE outbox SET created_at = now() - interval '25 hours', next_attempt_at = now() - interval '2 days', attempts = 12 WHERE target = {0}");

        await job.SendDueAsync(100, Ct);

        var dead = (await RowAsync(to)).ShouldNotBeNull();
        dead.DeadAt.ShouldNotBeNull();
        dead.Payload.ShouldContain("Kupro added 2 AI hours", Case.Sensitive, "kept, so an operator can retry it");
        (dead.Attempts, dead.Failure).ShouldBe((13, OutboxFailure.Unavailable));
        await DueNowAsync(to);
        await job.SendDueAsync(100, Ct);
        _sender.Attempts(to).ShouldBe(1, "the job leaves a given-up row to the operator");
        (await job.TidyAsync(Ct)).Dead.ShouldBeGreaterThanOrEqualTo(1);

        var operatorClient = Operator();
        var page = await GetAsync<OutboxDeadPage>(operatorClient, "/api/v1/operator/outbox?limit=200");
        var listed = page.Items.Where(m => m.Id == id).ShouldHaveSingleItem();
        (listed.Target, listed.Kind, listed.Summary, listed.Failure, listed.Error).ShouldBe(
            (to, EmailKinds.HoursDecision, "Queued", OutboxFailure.Unavailable, "IOException: SMTP is down"));
        listed.DeletesAt.ShouldBe(listed.CreatedAt.AddDays(30));

        // Still down: it fails again and stays, with the attempt counted.
        var again = await ReadAsync<OutboxRetried>(await operatorClient.PostAsJsonAsync(
            "/api/v1/operator/outbox/retry", new OutboxIdsRequest([id, Guid.NewGuid()]), Json.Options, Ct));
        again.Skipped.ShouldBe(1, "an id that isn't given up is skipped");
        again.Items.ShouldHaveSingleItem().ShouldBe(new OutboxRetryOutcome(id, false, OutboxFailure.Unavailable, "IOException: SMTP is down"));
        var stillDead = (await RowAsync(to)).ShouldNotBeNull();
        (stillDead.DeadAt, stillDead.Attempts).ShouldBe((dead.DeadAt, 14));

        // Back up: the retry sends it once and the row is gone.
        _sender.FailTimes(to, 0);
        var sent = await ReadAsync<OutboxRetried>(await operatorClient.PostAsJsonAsync(
            "/api/v1/operator/outbox/retry", new OutboxIdsRequest([id]), Json.Options, Ct));
        sent.Items.ShouldHaveSingleItem().Sent.ShouldBeTrue();
        _sender.To(to).ShouldHaveSingleItem().Body.ShouldBe("Kupro added 2 AI hours");
        (await CountAsync(to)).ShouldBe(0);

        var log = await GetAsync<OperatorLogPage>(operatorClient, "/api/v1/operator/actions?limit=200");
        log.Items.Where(a => a.Kind == OperatorActionKind.RetryOutbox && a.Operator == "Olga Outbox").Select(a => a.Note)
            .ShouldBe(["hours-decision: sent", "hours-decision: failed again (Unavailable)"], ignoreOrder: true);
    }

    [Fact]
    public async Task An_operator_deletes_given_up_emails_and_nobody_but_an_operator_may()
    {
        var to = Address();
        await using var scope = _app.Services.CreateAsyncScope();
        var id = (await QueueAsync(scope, to)).Id;
        var operatorClient = Operator();

        var notDeadYet = await ReadAsync<OutboxDeleted>(await operatorClient.PostAsJsonAsync(
            "/api/v1/operator/outbox/delete", new OutboxIdsRequest([id]), Json.Options, Ct));
        notDeadYet.ShouldBe(new OutboxDeleted(0, 1), "only a given-up message can be deleted");

        await SqlAsync(to, "UPDATE outbox SET dead_at = now(), failure = 'Rejected' WHERE target = {0}");
        var member = Factory.CreateUserClient(TestUser.New("Not Operator"));
        (await member.PostAsJsonAsync("/api/v1/operator/outbox/delete", new OutboxIdsRequest([id]), Json.Options, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await member.GetAsync("/api/v1/operator/outbox", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var rejected = await GetAsync<OutboxDeadPage>(operatorClient, "/api/v1/operator/outbox?failure=rejected&limit=200");
        rejected.Items.ShouldContain(m => m.Id == id);
        rejected.Items.ShouldAllBe(m => m.Failure == OutboxFailure.Rejected);

        var deleted = await ReadAsync<OutboxDeleted>(await operatorClient.PostAsJsonAsync(
            "/api/v1/operator/outbox/delete", new OutboxIdsRequest([id, id]), Json.Options, Ct));
        deleted.ShouldBe(new OutboxDeleted(1, 0));
        (await CountAsync(to)).ShouldBe(0);
        _sender.To(to).ShouldBeEmpty();
        var log = await GetAsync<OperatorLogPage>(operatorClient, "/api/v1/operator/actions?limit=200");
        log.Items.ShouldContain(a => a.Kind == OperatorActionKind.DeleteOutbox && a.Note == EmailKinds.HoursDecision && a.Operator == "Olga Outbox");
    }

    [Fact]
    public async Task Every_row_is_deleted_30_days_after_it_was_written()
    {
        var old = Address();
        var recent = Address();
        await using var scope = _app.Services.CreateAsyncScope();
        await QueueAsync(scope, old);
        await QueueAsync(scope, recent);
        await SqlAsync(old, "UPDATE outbox SET created_at = now() - interval '31 days', dead_at = now() - interval '30 days' WHERE target = {0}");
        await SqlAsync(recent, "UPDATE outbox SET created_at = now() - interval '29 days', dead_at = now() - interval '28 days' WHERE target = {0}");

        await scope.ServiceProvider.GetRequiredService<OutboxService>().TidyAsync(Ct);

        (await CountAsync(old)).ShouldBe(0);
        (await CountAsync(recent)).ShouldBe(1);
    }

    [Fact]
    public void A_permanent_SMTP_refusal_is_rejected_and_a_temporary_one_unavailable()
    {
        IOutboxHandler handler = new EmailOutboxHandler(_sender);
        handler.Classify(new SmtpCommandException(SmtpErrorCode.RecipientNotAccepted, SmtpStatusCode.MailboxUnavailable, "User unknown"))
            .ShouldBe(OutboxFailure.Rejected);
        handler.Classify(new SmtpCommandException(SmtpErrorCode.UnexpectedStatusCode, SmtpStatusCode.ServiceNotAvailable, "Try later"))
            .ShouldBe(OutboxFailure.Unavailable);
        handler.Classify(new IOException("Connection reset")).ShouldBe(OutboxFailure.Unavailable);
        handler.Classify(new InvalidOperationException("Bug")).ShouldBe(OutboxFailure.Other);
    }

    private static string Address() => $"{Guid.NewGuid():N}@outbox.test";

    private HttpClient Operator()
    {
        var client = _app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", KuproApiFactory.CreateJwt(TestUser.New("Olga Outbox"), realmRoles: ["kupro-operator"]));
        return client;
    }

    private static async Task<KuproDbContext> DbAsync(AsyncServiceScope scope) =>
        await scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>().CreateDbContextAsync(Ct);

    private static async Task<OutboxMessage> QueueAsync(AsyncServiceScope scope, string to)
    {
        await using var db = await DbAsync(scope);
        var row = scope.ServiceProvider.GetRequiredService<EmailOutbox>()
            .Add(db, new EmailMessage(to, "Queued", "Kupro added 2 AI hours"), EmailKinds.HoursDecision);
        await db.SaveChangesAsync(Ct);
        return row;
    }

    private async Task<OutboxMessage?> RowAsync(string to)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        await using var db = await DbAsync(scope);
        return await db.OutboxMessages.AsNoTracking().SingleOrDefaultAsync(e => e.Target == to, Ct);
    }

    private async Task<int> CountAsync(string to)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        await using var db = await DbAsync(scope);
        return await db.OutboxMessages.CountAsync(e => e.Target == to, Ct);
    }

    // Long overdue: a pass takes the oldest 100, and other classes leave due rows behind.
    private Task DueNowAsync(string to) => SqlAsync(to, "UPDATE outbox SET next_attempt_at = now() - interval '2 days' WHERE target = {0}");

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

/// <summary>With key storage, as in production: the email is encrypted in the table and sent as written (ADR-025).</summary>
[Collection(nameof(StorageTests))]
public sealed class OutboxEncryptionTests(PostgresFixture postgres, StorageFixture storage)
    : ApiTestBase(postgres, new Dictionary<string, string?>(storage.Settings.Where(s => s.Key.StartsWith("KeyStorage:", StringComparison.Ordinal)))),
        IClassFixture<StorageFixture>
{
    [Fact]
    public async Task A_queued_email_is_encrypted_at_rest_and_sent_as_written()
    {
        var to = $"{Guid.NewGuid():N}@outbox.test";
        const string Body = "Accept your invite: https://kupro.test/beta/accept#secret-token";
        var sent = new ConcurrentQueue<EmailMessage>();
        await using var app = Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IEmailSender>(new Recording(sent))));
        await using var scope = app.Services.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<EmailOutbox>();
        OutboxMessage row;
        await using (var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>().CreateDbContextAsync(Ct))
        {
            row = outbox.Add(db, new EmailMessage(to, "Your invite", Body), EmailKinds.BetaInvite);
            await db.SaveChangesAsync(Ct);
            var stored = await db.OutboxMessages.AsNoTracking().SingleAsync(e => e.Target == to, Ct);
            stored.Encrypted.ShouldBeTrue();
            stored.Payload.ShouldNotContain("secret-token");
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

[CollectionDefinition(nameof(OutboxRunsAlone), DisableParallelization = true)]
public sealed class OutboxRunsAlone;
