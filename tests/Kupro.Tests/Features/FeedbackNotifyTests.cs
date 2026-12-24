using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kupro.Api.Data;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Feedback;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Kupro.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kupro.Tests.Features;

/// <summary>
/// Task 079: a site's notification list. An address hears nothing but the confirmation until it confirms, any email
/// can stop the rest for good, and a busy hour or a daily list sends one summary instead of many.
/// </summary>
public sealed partial class FeedbackNotifyTests : ApiTestBase
{
    private const string Site = "https://shop.example.com";
    private const string App = "https://app.kupro.example";

    private readonly TestClock _clock;
    private readonly string _support = $"support-{Guid.NewGuid():N}@example.com";
    private HttpClient _owner = null!;
    private TestUser _me = null!;
    private WorkspaceSummary _workspace = null!;
    private string Ws => $"/api/v1/workspaces/{_workspace.Slug}";

    public FeedbackNotifyTests(PostgresFixture postgres) : this(postgres, new TestClock()) { }

    private FeedbackNotifyTests(PostgresFixture postgres, TestClock clock) : base(postgres, new Dictionary<string, string?>
    {
        ["Feedback:ReportsPerAddressPerHour"] = "100",
        ["Api:PublicUrl"] = App,
    }, clock) => _clock = clock;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        (_owner, _workspace, _me) = await NewWorkspaceAsync();
        await ReadAsync<ProjectResponse>(await _owner.PostAsJsonAsync($"{Ws}/projects", new CreateProjectRequest("WEB", "Website"), Json.Options, Ct),
            HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_new_site_emails_its_creator_each_report_with_a_link_and_a_plain_first_line()
    {
        var key = await KeyAsync();

        key.Notify.ShouldBe(FeedbackNotify.Each);
        key.Notified.ShouldBe(1);
        var me = (await ListAsync(key.Id)).ShouldHaveSingleItem();
        me.Address.ShouldBe(_me.Email.ToLowerInvariant());
        me.State.ShouldBe(FeedbackNotifyState.Confirmed);
        (await MailAsync(_me.Email)).ShouldBeEmpty();

        await ReportAsync(key.Key, "Checkout fails, see https://evil.example/pay or www.evil.example and evil.example\nMore here.");

        var mail = (await MailAsync(_me.Email)).ShouldHaveSingleItem();
        mail.Kind.ShouldBe(EmailKinds.FeedbackNotify);
        mail.Subject.ShouldBe("New report on shop.example.com: WEB-1");
        mail.Text.ShouldContain($"{App}/w/{_workspace.Slug}/p/WEB?issue=WEB-1");
        mail.Text.ShouldContain("“Checkout fails, see [link] or [link] and [link]”");
        mail.Text.ShouldNotContain("evil");
        mail.Text.ShouldNotContain("More here");
        mail.Text.ShouldContain($"An Owner of {_workspace.Name} added this address");
        Token("stop", mail).ShouldStartWith(FeedbackNotifications.TokenPrefix);
    }

    [Fact]
    public async Task An_added_address_gets_one_confirmation_and_nothing_else_until_it_confirms()
    {
        var key = await KeyAsync();
        var added = await AddAsync(key.Id, $"  {_support.ToUpperInvariant()} ");

        added.Address.ShouldBe(_support);
        added.State.ShouldBe(FeedbackNotifyState.Waiting);
        added.CanResend.ShouldBeFalse();
        (await GetAsync<List<FeedbackKeyResponse>>(_owner, $"{Ws}/feedback/keys")).Single().NotifyWaiting.ShouldBe(1);
        var confirm = (await MailAsync(_support)).ShouldHaveSingleItem();
        confirm.Kind.ShouldBe(EmailKinds.FeedbackNotifyConfirm);
        confirm.Subject.ShouldBe("Confirm emails about feedback on shop.example.com");
        confirm.Text.ShouldContain($"an Owner of {_workspace.Name}");
        await using (var json = await _owner.GetStreamAsync($"{Ws}/feedback/keys/{key.Id}/notifications", Ct))
        {
            (await new StreamReader(json).ReadToEndAsync(Ct)).ShouldNotContain("token", Case.Insensitive);
        }

        await ReportAsync(key.Key);
        (await MailAsync(_support)).Count.ShouldBe(1);

        await PressAsync("confirm", Token("confirm", confirm));
        await PressAsync("confirm", Token("confirm", confirm));
        (await ListAsync(key.Id)).Single(t => t.Address == _support).State.ShouldBe(FeedbackNotifyState.Confirmed);

        await ReportAsync(key.Key);
        (await MailAsync(_support)).Last().Subject.ShouldBe("New report on shop.example.com: WEB-2");
    }

    [Fact]
    public async Task A_stop_is_for_good_and_survives_removing_and_adding_again()
    {
        var key = await KeyAsync();
        var added = await AddAsync(key.Id, _support);
        await PressAsync("confirm", Token("confirm", (await MailAsync(_support)).Single()));
        await ReportAsync(key.Key);

        // A stop also deletes what is still queued, which is everything here: nothing sends in tests.
        await PressAsync("stop", Token("stop", (await MailAsync(_support)).Last()));
        await ReportAsync(key.Key);
        (await MailAsync(_support)).ShouldBeEmpty();

        (await _owner.DeleteAsync($"{Ws}/feedback/keys/{key.Id}/notifications/{added.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ListAsync(key.Id)).ShouldNotContain(t => t.Address == _support);
        var again = await AddAsync(key.Id, _support);
        again.Id.ShouldBe(added.Id);
        again.State.ShouldBe(FeedbackNotifyState.Stopped);
        (await MailAsync(_support)).ShouldBeEmpty();

        // "Ask again" is the only way back, and it is a confirmation like the first.
        _clock.Advance(TimeSpan.FromDays(1));
        var asked = await ReadAsync<FeedbackNotifyTargetResponse>(await ResendAsync(key.Id, added.Id));
        asked.State.ShouldBe(FeedbackNotifyState.Waiting);
        var confirm = (await MailAsync(_support)).Last();
        confirm.Kind.ShouldBe(EmailKinds.FeedbackNotifyConfirm);
        await ReportAsync(key.Key);
        (await MailAsync(_support)).Count.ShouldBe(1);
        await PressAsync("confirm", Token("confirm", confirm));
        (await ListAsync(key.Id)).Single(t => t.Address == _support).State.ShouldBe(FeedbackNotifyState.Confirmed);
    }

    [Fact]
    public async Task Confirmations_go_once_a_day_and_three_times_ever()
    {
        var key = await KeyAsync();
        var added = await AddAsync(key.Id, _support);

        await ShouldBeProblemAsync(await ResendAsync(key.Id, added.Id), HttpStatusCode.TooManyRequests, "feedback_notify_limit");
        _clock.Advance(TimeSpan.FromDays(1));
        await ReadAsync<FeedbackNotifyTargetResponse>(await ResendAsync(key.Id, added.Id));
        _clock.Advance(TimeSpan.FromDays(1));
        (await ReadAsync<FeedbackNotifyTargetResponse>(await ResendAsync(key.Id, added.Id))).CanResend.ShouldBeFalse();
        _clock.Advance(TimeSpan.FromDays(1));
        await ShouldBeProblemAsync(await ResendAsync(key.Id, added.Id), HttpStatusCode.TooManyRequests, "feedback_notify_limit");

        // Removing and adding again doesn't reset the count: removing deletes the queued ones, adding sends none.
        (await MailAsync(_support)).Count.ShouldBe(3);
        await _owner.DeleteAsync($"{Ws}/feedback/keys/{key.Id}/notifications/{added.Id}", Ct);
        await AddAsync(key.Id, _support);
        (await MailAsync(_support)).ShouldBeEmpty();

        var mine = (await ListAsync(key.Id)).Single(t => t.Address != _support);
        await ShouldBeProblemAsync(await ResendAsync(key.Id, mine.Id), HttpStatusCode.Conflict, "feedback_notify_confirmed");
    }

    [Fact]
    public async Task A_confirmation_link_is_useless_after_seven_days_or_once_removed()
    {
        var key = await KeyAsync();
        var added = await AddAsync(key.Id, _support);
        var token = Token("confirm", (await MailAsync(_support)).Single());

        _clock.Advance(TimeSpan.FromDays(8));
        await ShouldBeProblemAsync(await PostTokenAsync("confirm", token), HttpStatusCode.NotFound, "link_invalid");

        var fresh = await ReadAsync<FeedbackNotifyTargetResponse>(await ResendAsync(key.Id, added.Id));
        fresh.State.ShouldBe(FeedbackNotifyState.Waiting);
        token = Token("confirm", (await MailAsync(_support)).Last());
        await _owner.DeleteAsync($"{Ws}/feedback/keys/{key.Id}/notifications/{added.Id}", Ct);
        await ShouldBeProblemAsync(await PostTokenAsync("confirm", token), HttpStatusCode.NotFound, "link_invalid");
    }

    [Fact]
    public async Task An_unverified_creator_is_asked_to_confirm_like_anyone()
    {
        await InDbAsync(db => db.Users.Where(u => u.Email == _me.Email).ExecuteUpdateAsync(u => u.SetProperty(x => x.EmailVerified, false), Ct));

        var key = await KeyAsync();

        (await ListAsync(key.Id)).Single().State.ShouldBe(FeedbackNotifyState.Waiting);
        (await MailAsync(_me.Email)).Single().Kind.ShouldBe(EmailKinds.FeedbackNotifyConfirm);
        await ReportAsync(key.Key);
        (await MailAsync(_me.Email)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Off_sends_nothing()
    {
        var key = await KeyAsync(FeedbackNotify.Off);

        await ReportAsync(key.Key);
        await SendDueAsync(key.Id, TimeSpan.FromDays(1));

        (await MailAsync(_me.Email)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Past_twenty_in_an_hour_the_rest_wait_for_one_summary()
    {
        var now = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromMinutes(61 - now.Minute) - TimeSpan.FromSeconds(now.Second));
        var key = await KeyAsync();

        for (var i = 0; i < FeedbackNotifications.EachPerHour + 2; i++)
        {
            await ReportAsync(key.Key);
        }

        (await MailAsync(_me.Email)).Count.ShouldBe(FeedbackNotifications.EachPerHour);
        await SendDueAsync(key.Id, TimeSpan.Zero);
        (await MailAsync(_me.Email)).Count.ShouldBe(FeedbackNotifications.EachPerHour);

        await SendDueAsync(key.Id, TimeSpan.FromHours(1));
        await SendDueAsync(key.Id, TimeSpan.Zero);
        var summary = (await MailAsync(_me.Email)).Skip(FeedbackNotifications.EachPerHour).ShouldHaveSingleItem();
        summary.Subject.ShouldBe("2 more reports on shop.example.com in the last hour");
        summary.Text.ShouldContain("WEB-21");
        summary.Text.ShouldContain("WEB-22");
        summary.Text.ShouldContain($"{App}/w/{_workspace.Slug}/p/WEB");
    }

    [Fact]
    public async Task Daily_sends_one_email_a_day_and_nothing_on_a_quiet_day()
    {
        var key = await KeyAsync(FeedbackNotify.Daily);
        await ReportAsync(key.Key);
        await ReportAsync(key.Key);

        await SendDueAsync(key.Id, TimeSpan.Zero);
        (await MailAsync(_me.Email)).ShouldBeEmpty();

        await SendDueAsync(key.Id, TimeSpan.FromDays(1));
        var daily = (await MailAsync(_me.Email)).ShouldHaveSingleItem();
        daily.Subject.ShouldBe("2 new reports on shop.example.com");
        daily.Text.ShouldContain("WEB-1");
        daily.Text.ShouldContain("WEB-2");

        await SendDueAsync(key.Id, TimeSpan.FromDays(1));
        (await MailAsync(_me.Email)).Count.ShouldBe(1);
    }

    [Fact]
    public void The_daily_email_waits_for_the_sites_time()
    {
        var at = new TimeOnly(15, 30);
        FeedbackNotifications.LastDaily(new DateTimeOffset(2026, 1, 10, 15, 30, 0, TimeSpan.Zero), at)
            .ShouldBe(new DateTimeOffset(2026, 1, 10, 15, 30, 0, TimeSpan.Zero));
        FeedbackNotifications.LastDaily(new DateTimeOffset(2026, 1, 10, 15, 29, 0, TimeSpan.Zero), at)
            .ShouldBe(new DateTimeOffset(2026, 1, 9, 15, 30, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task The_daily_email_goes_out_at_the_time_an_Owner_picks()
    {
        var key = await KeyAsync(FeedbackNotify.Daily);
        key.NotifyAtUtc.ShouldBe(FeedbackNotifications.DefaultDailyAtUtc);
        var soon = _clock.GetUtcNow().UtcDateTime.AddHours(2);
        var at = new TimeOnly(soon.Hour, soon.Minute);
        var changed = await ReadAsync<FeedbackKeyResponse>(await _owner.PatchAsJsonAsync($"{Ws}/feedback/keys/{key.Id}",
            new UpdateFeedbackKeyRequest(NotifyAtUtc: at), Json.Options, Ct));
        changed.NotifyAtUtc.ShouldBe(at);
        changed.Notify.ShouldBe(FeedbackNotify.Daily);
        await ReportAsync(key.Key);

        await SendDueAsync(key.Id, TimeSpan.FromHours(1));
        (await MailAsync(_me.Email)).ShouldBeEmpty();
        await SendDueAsync(key.Id, TimeSpan.FromMinutes(61));
        (await MailAsync(_me.Email)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_report_filed_after_the_daily_email_waits_for_the_next()
    {
        var key = await KeyAsync(FeedbackNotify.Daily);
        await ReportAsync(key.Key);
        await SendDueAsync(key.Id, TimeSpan.FromDays(1));
        await ReportAsync(key.Key);
        // As one whose screenshot was still uploading when the email went out.
        await InDbAsync(db => db.FeedbackReports.Where(r => r.KeyId == key.Id && r.NotifyPending)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.CreatedAt, r => r.CreatedAt.AddDays(-1)), Ct));

        await SendDueAsync(key.Id, TimeSpan.Zero);
        (await MailAsync(_me.Email)).Count.ShouldBe(1);
        await SendDueAsync(key.Id, TimeSpan.FromDays(1));
        (await MailAsync(_me.Email)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task The_daily_email_quotes_the_report_not_a_title_changed_since()
    {
        var key = await KeyAsync(FeedbackNotify.Daily);
        await ReportAsync(key.Key, "The basket is empty");
        await InDbAsync(db => db.Issues.Where(i => i.Key == "WEB-1").ExecuteUpdateAsync(u => u.SetProperty(i => i.Title, "Internal words"), Ct));

        await SendDueAsync(key.Id, TimeSpan.FromDays(1));

        var daily = (await MailAsync(_me.Email)).ShouldHaveSingleItem();
        daily.Text.ShouldContain("“The basket is empty”");
        daily.Text.ShouldNotContain("Internal words");
    }

    [Fact]
    public async Task Turning_it_off_drops_what_waits_even_if_turned_on_again()
    {
        var key = await KeyAsync(FeedbackNotify.Daily);
        await ReportAsync(key.Key);
        foreach (var notify in new[] { FeedbackNotify.Off, FeedbackNotify.Daily })
        {
            await ReadAsync<FeedbackKeyResponse>(await _owner.PatchAsJsonAsync($"{Ws}/feedback/keys/{key.Id}",
                new UpdateFeedbackKeyRequest(Notify: notify), Json.Options, Ct));
        }

        await SendDueAsync(key.Id, TimeSpan.FromDays(1));
        (await MailAsync(_me.Email)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Stopping_or_removing_deletes_emails_still_queued_for_that_site_only()
    {
        var key = await KeyAsync();
        var other = await KeyAsync();
        await ReportAsync(key.Key);
        await ReportAsync(other.Key);
        await ReportAsync(other.Key);

        await PressAsync("stop", Token("stop", (await MailAsync(_me.Email)).First()));
        (await MailAsync(_me.Email)).Count.ShouldBe(2);

        await _owner.DeleteAsync($"{Ws}/feedback/keys/{other.Id}/notifications/{(await ListAsync(other.Id)).Single().Id}", Ct);
        (await MailAsync(_me.Email)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Saying_no_to_an_ask_again_stops_it_again()
    {
        var key = await KeyAsync();
        var added = await AddAsync(key.Id, _support);
        await PressAsync("stop", Token("stop", (await MailAsync(_support)).Single()));
        _clock.Advance(TimeSpan.FromDays(1));
        await ReadAsync<FeedbackNotifyTargetResponse>(await ResendAsync(key.Id, added.Id));
        var asked = (await MailAsync(_support)).Single();

        await PressAsync("stop", Token("stop", asked));

        (await ListAsync(key.Id)).Single(t => t.Id == added.Id).State.ShouldBe(FeedbackNotifyState.Stopped);
        await ShouldBeProblemAsync(await PostTokenAsync("confirm", Token("confirm", asked)), HttpStatusCode.NotFound, "link_invalid");
    }

    [Fact]
    public async Task Adding_and_asking_at_once_keep_to_the_limits()
    {
        var key = await KeyAsync();
        for (var i = 2; i < FeedbackNotifications.MaxTargets; i++)
        {
            await AddAsync(key.Id, $"{i}-{_support}");
        }

        var adds = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => PostAddAsync(key.Id, $"at-once-{i}-{_support}")));
        adds.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1);

        _clock.Advance(TimeSpan.FromDays(1));
        var target = (await ListAsync(key.Id)).First(t => t.State == FeedbackNotifyState.Waiting);
        var asks = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ResendAsync(key.Id, target.Id)));
        asks.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
    }

    [Fact]
    public async Task An_unknown_channel_is_refused()
    {
        var key = await KeyAsync();

        (await _owner.PostAsJsonAsync($"{Ws}/feedback/keys/{key.Id}/notifications", new { address = _support, channel = 1 }, Json.Options, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Only_Owners_see_or_change_the_list()
    {
        var key = await KeyAsync();
        var member = await JoinAsync(WorkspaceRole.Member);

        (await member.GetAsync($"{Ws}/feedback/keys/{key.Id}/notifications", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await member.PostAsJsonAsync($"{Ws}/feedback/keys/{key.Id}/notifications", new AddFeedbackNotifyTargetRequest(_support), Json.Options, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Another_workspaces_list_is_out_of_reach()
    {
        var key = await KeyAsync();
        var mine = (await ListAsync(key.Id)).Single();
        var (other, otherWs, _) = await NewWorkspaceAsync("Other");
        var there = $"/api/v1/workspaces/{otherWs.Slug}/feedback/keys/{key.Id}/notifications";

        await ShouldBeProblemAsync(await other.GetAsync(there, Ct), HttpStatusCode.NotFound, "feedback_key_not_found");
        await ShouldBeProblemAsync(await other.DeleteAsync($"{there}/{mine.Id}", Ct), HttpStatusCode.NotFound, "feedback_notify_target_not_found");
        await ShouldBeProblemAsync(await other.PostAsync($"{there}/{mine.Id}/resend", null, Ct), HttpStatusCode.NotFound,
            "feedback_notify_target_not_found");
    }

    [Fact]
    public async Task The_list_takes_twenty_real_addresses_once_each()
    {
        var key = await KeyAsync();

        await ShouldBeProblemAsync(await PostAddAsync(key.Id, "not an address"), HttpStatusCode.BadRequest, "address_invalid");
        await ShouldBeProblemAsync(await PostAddAsync(key.Id, $"Jane <{_support}>"), HttpStatusCode.BadRequest, "address_invalid");
        await ShouldBeProblemAsync(await PostAddAsync(key.Id, _me.Email.ToUpperInvariant()), HttpStatusCode.Conflict, "feedback_notify_exists");
        for (var i = 1; i < FeedbackNotifications.MaxTargets; i++)
        {
            await AddAsync(key.Id, $"{i}-{_support}");
        }

        await ShouldBeProblemAsync(await PostAddAsync(key.Id, _support), HttpStatusCode.Conflict, "feedback_notify_full");
    }

    [Fact]
    public async Task Without_a_public_address_nothing_is_sent()
    {
        await using var app = Factory.WithWebHostBuilder(b => b.UseSetting("Api:PublicUrl", ""));
        var key = await ReadAsync<FeedbackKeyResponse>(await AsOwner(app).PostAsJsonAsync($"{Ws}/feedback/keys",
            new CreateFeedbackKeyRequest("Shop", "WEB", [Site]), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<FeedbackNotifyTargetResponse>(await AsOwner(app).PostAsJsonAsync($"{Ws}/feedback/keys/{key.Id}/notifications",
            new AddFeedbackNotifyTargetRequest(_support), Json.Options, Ct), HttpStatusCode.Created);

        await ShouldBeProblemAsync(await AsOwner(app).PostAsync($"{Ws}/feedback/keys/{key.Id}/notifications/{(await ListAsync(key.Id)).Last().Id}/resend",
            null, Ct), HttpStatusCode.ServiceUnavailable, "feedback_notify_unavailable");
        (await MailAsync(_support)).ShouldBeEmpty();
    }

    private HttpClient AsOwner(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> app)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = _owner.DefaultRequestHeaders.Authorization;
        return client;
    }

    private async Task<FeedbackKeyResponse> KeyAsync(FeedbackNotify notify = FeedbackNotify.Each) =>
        await ReadAsync<FeedbackKeyResponse>(await _owner.PostAsJsonAsync($"{Ws}/feedback/keys",
            new CreateFeedbackKeyRequest("Shop", "WEB", [Site], Notify: notify), Json.Options, Ct), HttpStatusCode.Created);

    private async Task<List<FeedbackNotifyTargetResponse>> ListAsync(Guid key) =>
        await GetAsync<List<FeedbackNotifyTargetResponse>>(_owner, $"{Ws}/feedback/keys/{key}/notifications");

    private async Task<HttpResponseMessage> PostAddAsync(Guid key, string address) =>
        await _owner.PostAsJsonAsync($"{Ws}/feedback/keys/{key}/notifications", new AddFeedbackNotifyTargetRequest(address), Json.Options, Ct);

    private async Task<FeedbackNotifyTargetResponse> AddAsync(Guid key, string address) =>
        await ReadAsync<FeedbackNotifyTargetResponse>(await PostAddAsync(key, address), HttpStatusCode.Created);

    private async Task<HttpResponseMessage> ResendAsync(Guid key, Guid target) =>
        await _owner.PostAsync($"{Ws}/feedback/keys/{key}/notifications/{target}/resend", null, Ct);

    private async Task ReportAsync(string key, string text = "The basket is empty")
    {
        using var anonymous = Factory.CreateClient();
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/v1/feedback")
        {
            Content = JsonContent.Create(new FeedbackRequest(text), options: Json.Options),
            Headers = { { FeedbackIntakeService.KeyHeader, key }, { "Origin", Site } },
        };
        (await anonymous.SendAsync(message, Ct)).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    /// <summary>Moves the clock on, then runs the job's pass for this key, as the job would.</summary>
    private async Task SendDueAsync(Guid key, TimeSpan later)
    {
        _clock.Advance(later);
        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<FeedbackNotifications>().SendDueAsync(key, Ct);
    }

    private async Task<HttpResponseMessage> PostTokenAsync(string step, string token)
    {
        using var anonymous = Factory.CreateClient();
        return await anonymous.PostAsJsonAsync($"/api/v1/feedback/emails/{step}", new FeedbackLinkRequest(token), Json.Options, Ct);
    }

    private async Task PressAsync(string step, string token) =>
        (await PostTokenAsync(step, token)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

    private async Task<HttpClient> JoinAsync(WorkspaceRole role)
    {
        var user = TestUser.New("Joiner");
        var client = Factory.CreateUserClient(user);
        var invited = await ReadAsync<MemberResponse>(await _owner.PostAsJsonAsync($"{Ws}/members",
            new InviteMemberRequest(user.Email, role), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<WorkspaceSummary>(await client.PostAsync($"/api/v1/invites/{invited.Id}/accept", null, Ct));
        return client;
    }

    private async Task InDbAsync(Func<KuproDbContext, Task> use)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<WorkspaceContext>().SetForSystem(_workspace.Id);
        await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>().CreateDbContextAsync(Ct);
        await use(db);
    }

    /// <summary>The emails waiting for this address, oldest first. The job that sends them is off in tests.</summary>
    private async Task<List<Mail>> MailAsync(string address)
    {
        List<Mail> mails = [];
        var target = address.ToLowerInvariant();
        await InDbAsync(async db =>
        {
            foreach (var row in await db.OutboxMessages.AsNoTracking().Where(m => m.Target == target).OrderBy(m => m.Id).ToListAsync(Ct))
            {
                mails.Add(new Mail(row.Kind, row.Summary, JsonSerializer.Deserialize<EmailMessage>(row.Payload, JsonSerializerOptions.Web)!.Body));
            }
        });
        return mails;
    }

    private static string Token(string step, Mail mail) =>
        Uri.UnescapeDataString(LinkToken().Matches(mail.Text).Single(m => m.Groups[1].Value == step).Groups[2].Value);

    [GeneratedRegex(@"/feedback-emails/(confirm|stop)\?token=(\S+)")]
    private static partial Regex LinkToken();

    private sealed record Mail(string Kind, string Subject, string Text);

    private sealed class TestClock : TimeProvider
    {
        private TimeSpan _offset;

        public void Advance(TimeSpan by) => _offset += by;

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + _offset;
    }
}
