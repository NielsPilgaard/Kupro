using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kupro.Api.Data;
using Kupro.Api.Features.Attachments;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Exports;
using Kupro.Api.Features.Feedback;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Sprints;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Kupro.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Kupro.Tests.Features;

/// <summary>
/// Task 047 §3: the emails a reporter gets about their feedback. A claimed address hears nothing but the question until
/// it confirms, no email repeats itself, and any of them can stop the rest.
/// </summary>
public sealed partial class FeedbackStatusEmailTests : ApiTestBase
{
    private const string Site = "https://shop.example.com";
    private const string OwnSite = "https://app.kupro.example";
    private const string Own = "/api/v1/me/feedback";
    private const string Text = "The basket is empty\nIt was full a minute ago.";

    private readonly TestClock _clock;
    private readonly string _jane = $"jane-{Guid.NewGuid():N}@example.com";
    private HttpClient _owner = null!;
    private WorkspaceSummary _workspace = null!;
    private string Ws => $"/api/v1/workspaces/{_workspace.Slug}";

    public FeedbackStatusEmailTests(PostgresFixture postgres) : this(postgres, new TestClock()) { }

    private FeedbackStatusEmailTests(PostgresFixture postgres, TestClock clock) : base(postgres, new Dictionary<string, string?>
    {
        ["Feedback:ReportsPerReporterPerHour"] = "3",
        ["Api:PublicUrl"] = OwnSite + "/",
    }, clock) => _clock = clock;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        (_owner, _workspace, _) = await NewWorkspaceAsync();
        await ReadAsync<ProjectResponse>(await _owner.PostAsJsonAsync($"{Ws}/projects", new CreateProjectRequest("WEB", "Website"), Json.Options, Ct),
            HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_claimed_address_is_only_asked_to_confirm_and_the_email_carries_nothing_from_the_report()
    {
        var received = await ReportAsync((await KeyAsync()).Key);

        received.Updates.ShouldBe(FeedbackNotice.Confirm);
        var mail = (await MailAsync(_jane)).ShouldHaveSingleItem();
        mail.Kind.ShouldBe(EmailKinds.FeedbackConfirm);
        mail.Subject.ShouldBe("Want news about your feedback to shop.example.com?");
        mail.Text.ShouldContain("WEB-1");
        mail.Text.ShouldContain($"{OwnSite}/feedback-emails/confirm?token=");
        mail.Text.ShouldContain($"{OwnSite}/feedback-emails/stop?token=");
        mail.Text.ShouldNotContain("basket");
        mail.Text.ShouldNotContain("Our secret key name");

        await MoveAsync("WEB-1", IssueState.InProgress);
        await MoveAsync("WEB-1", IssueState.Done);
        (await MailAsync(_jane)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_confirmed_reporter_hears_each_stage_once()
    {
        await ReportAsync((await KeyAsync()).Key);
        await ConfirmAsync(_jane);
        (await MailAsync(_jane)).Count.ShouldBe(1, "nothing has happened with it yet");

        await MoveAsync("WEB-1", IssueState.Todo);
        await MoveAsync("WEB-1", IssueState.InProgress);
        await MoveAsync("WEB-1", IssueState.InReview);
        await MoveAsync("WEB-1", IssueState.InProgress);
        await MoveAsync("WEB-1", IssueState.Done);
        await ReadAsync<IssueDetail>(await _owner.PatchAsJsonAsync($"{Ws}/issues/WEB-1", new UpdateIssueRequest(Title: "Renamed"), Json.Options, Ct));

        var mails = await MailAsync(_jane);
        mails.Skip(1).Select(m => m.Subject).ShouldBe(["We're working on your feedback (WEB-1)", "Your feedback is fixed (WEB-1)"]);
        mails.Skip(1).ShouldAllBe(m => m.Kind == EmailKinds.FeedbackStatus && m.Text.Contains("/feedback-emails/stop?token=") && !m.Text.Contains("basket"));

        // Reopened is news again, and so is closing it without a change.
        await MoveAsync("WEB-1", IssueState.InProgress);
        await MoveAsync("WEB-1", IssueState.Canceled);
        (await MailAsync(_jane)).Skip(3).Select(m => m.Subject)
            .ShouldBe(["We're working on your feedback (WEB-1)", "Your feedback is closed (WEB-1)"]);

        // The next report needs no new confirmation.
        (await ReportAsync((await KeyAsync()).Key)).Updates.ShouldBe(FeedbackNotice.Confirm, "the answer must not show that the address is known");
        (await MailAsync(_jane))[^1].Subject.ShouldBe("We got your feedback (WEB-2)");
    }

    [Fact]
    public async Task Confirming_late_catches_up_with_what_happened_and_twice_is_fine()
    {
        await ReportAsync((await KeyAsync()).Key);
        await MoveAsync("WEB-1", IssueState.InProgress);
        await MoveAsync("WEB-1", IssueState.Done);
        var token = Token("confirm", (await MailAsync(_jane))[0]);

        (await PostTokenAsync("confirm", token)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await PostTokenAsync("confirm", token)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await MailAsync(_jane)).Skip(1).Select(m => m.Subject).ShouldBe(["Your feedback is fixed (WEB-1)"]);
    }

    [Fact]
    public async Task A_confirmation_link_expires_and_unknown_links_do_nothing()
    {
        await ReportAsync((await KeyAsync()).Key);
        var token = Token("confirm", (await MailAsync(_jane))[0]);
        _clock.Advance(FeedbackUpdates.ConfirmWindow + TimeSpan.FromMinutes(1));

        await ShouldBeProblemAsync(await PostTokenAsync("confirm", token), HttpStatusCode.NotFound, "link_invalid");
        await ShouldBeProblemAsync(await PostTokenAsync("confirm", "nonsense"), HttpStatusCode.NotFound, "link_invalid");
        await ShouldBeProblemAsync(await PostTokenAsync("stop", "nonsense"), HttpStatusCode.BadRequest, "link_invalid");

        await InDbAsync(async db => (await db.FeedbackContacts.SingleAsync(Ct)).ConfirmedAt.ShouldBeNull());
    }

    [Fact]
    public async Task An_address_is_asked_at_most_once_a_day_and_three_times_ever()
    {
        var key = (await KeyAsync()).Key;
        await ReportAsync(key);
        await ReportAsync(key);
        (await MailAsync(_jane)).Count.ShouldBe(1);

        for (var day = 0; day < 4; day++)
        {
            _clock.Advance(FeedbackUpdates.ConfirmAgainAfter);
            await ReportAsync(key);
        }

        var asked = await MailAsync(_jane);
        asked.Count.ShouldBe(FeedbackUpdates.MaxConfirms);
        // A new link replaces the one before it.
        (await PostTokenAsync("confirm", Token("confirm", asked[0]))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostTokenAsync("confirm", Token("confirm", asked[^1]))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Stop_ends_every_email_also_for_later_reports_and_old_confirmation_links()
    {
        var key = (await KeyAsync()).Key;
        await ReportAsync(key);
        var first = (await MailAsync(_jane))[0];
        await ConfirmAsync(_jane);

        (await PostTokenAsync("stop", Token("stop", first))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await PostTokenAsync("stop", Token("stop", first))).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await MoveAsync("WEB-1", IssueState.InProgress);
        await ReportAsync(key);
        (await PostTokenAsync("confirm", Token("confirm", first))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await MailAsync(_jane)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_confirmed_address_need_not_confirm_again_after_its_last_report_was_deleted()
    {
        var key = (await KeyAsync()).Key;
        await ReportAsync(key);
        await ConfirmAsync(_jane);
        await DeleteAsync("WEB-1");
        await InDbAsync(async db => (await db.FeedbackContacts.SingleAsync(Ct)).Email.ShouldBeNull());

        (await ReportAsync(key)).Updates.ShouldBe(FeedbackNotice.Confirm, "the answer must not show that the address is known");

        (await MailAsync(_jane))[^1].Subject.ShouldBe("We got your feedback (WEB-2)");
    }

    [Fact]
    public async Task Deleting_an_addresss_last_report_leaves_only_a_hash_that_still_counts_and_stops()
    {
        var key = (await KeyAsync()).Key;
        await ReportAsync(key);
        await ReportAsync(key);
        var first = (await MailAsync(_jane))[0];
        await DeleteAsync("WEB-1");
        await InDbAsync(async db => (await db.FeedbackContacts.SingleAsync(Ct)).Email.ShouldBe(_jane, "another report still names it"));

        await DeleteAsync("WEB-2");

        await InDbAsync(async db =>
        {
            (await db.FeedbackReports.CountAsync(Ct)).ShouldBe(0);
            var contact = await db.FeedbackContacts.SingleAsync(Ct);
            (contact.Email, contact.ConfirmTokenHash, contact.ConfirmsSent).ShouldBe((null, null, 1));
            contact.EmailHash.ShouldNotBeNull();
        });

        // The limit goes on from where it was, and doesn't start over.
        for (var day = 0; day < 4; day++)
        {
            _clock.Advance(FeedbackUpdates.ConfirmAgainAfter);
            var issue = (await ReportAsync(key)).Reference;
            await DeleteAsync(issue);
        }

        (await MailAsync(_jane)).Count.ShouldBe(FeedbackUpdates.MaxConfirms);

        // The link in the oldest email still stops them, also when the next report brings the address back.
        (await PostTokenAsync("stop", Token("stop", first))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ReportAsync(key);
        await InDbAsync(async db =>
        {
            var contact = await db.FeedbackContacts.SingleAsync(Ct);
            (contact.Email, contact.EmailHash).ShouldBe((_jane, null));
            contact.StoppedAt.ShouldNotBeNull();
        });
    }

    [Fact]
    public async Task A_report_that_followed_a_deleted_issue_goes_back_to_its_own()
    {
        await ReportAsync((await KeyAsync()).Key);
        await ConfirmAsync(_jane);
        await CreateAsync(new CreateIssueRequest("WEB", "The rest of it"));
        await InDbAsync(async db =>
        {
            var rest = await db.Issues.Where(i => i.Key == "WEB-2").Select(i => i.Id).SingleAsync(Ct);
            await db.FeedbackReports.ExecuteUpdateAsync(s => s.SetProperty(r => r.FollowsIssueId, rest), Ct);
        });

        await DeleteAsync("WEB-2");
        await MoveAsync("WEB-1", IssueState.Done);

        (await MailAsync(_jane))[^1].Subject.ShouldBe("Your feedback is fixed (WEB-1)");
    }

    private async Task DeleteAsync(string issue) =>
        (await _owner.DeleteAsync($"{Ws}/issues/{issue}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

    [Fact]
    public async Task A_site_with_emails_off_sends_none_and_an_owner_turns_them_on_and_off()
    {
        var key = await KeyAsync(statusEmails: false);
        (await ReportAsync(key.Key)).Updates.ShouldBe(FeedbackNotice.None);
        (await MailAsync(_jane)).ShouldBeEmpty();

        (await SwitchAsync(key.Id, true)).StatusEmails.ShouldBeTrue();
        (await ReportAsync(key.Key)).Updates.ShouldBe(FeedbackNotice.Confirm);
        await ConfirmAsync(_jane);
        (await SwitchAsync(key.Id, false)).StatusEmails.ShouldBeFalse();
        await MoveAsync("WEB-2", IssueState.InProgress);

        (await MailAsync(_jane)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_report_without_an_address_gets_no_email_and_says_so()
    {
        var received = await ReportAsync((await KeyAsync()).Key, new FeedbackReporter("u-1", "Jane"));

        received.Updates.ShouldBe(FeedbackNotice.None);
        await InDbAsync(async db => (await db.FeedbackContacts.AnyAsync(Ct)).ShouldBeFalse());
    }

    [Fact]
    public async Task A_server_without_a_public_address_sends_no_links_that_lead_nowhere()
    {
        var key = (await KeyAsync()).Key;
        await using var app = Factory.WithWebHostBuilder(b => b.UseSetting("Api:PublicUrl", ""));

        var received = await ReadAsync<FeedbackReceived>(await SendAsync(key, Request(), app), HttpStatusCode.Created);

        received.Updates.ShouldBe(FeedbackNotice.None);
        (await MailAsync(_jane)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Confirming_on_a_server_that_lost_its_public_address_catches_up_with_nothing()
    {
        await ReportAsync((await KeyAsync()).Key);
        await MoveAsync("WEB-1", IssueState.Done);
        var token = Token("confirm", (await MailAsync(_jane))[0]);
        await using var app = Factory.WithWebHostBuilder(b => b.UseSetting("Api:PublicUrl", ""));
        using var anonymous = app.CreateClient();

        (await anonymous.PostAsJsonAsync("/api/v1/feedback/emails/confirm", new FeedbackLinkRequest(token), Json.Options, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await MailAsync(_jane)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Removing_a_duplicate_mark_tells_the_reporter_where_their_own_issue_is()
    {
        await ReportAsync((await KeyAsync()).Key);
        await ConfirmAsync(_jane);
        await CreateAsync(new CreateIssueRequest("WEB", "The real bug", State: IssueState.InProgress));
        var relation = await ReadAsync<IssueRelationResponse>(await _owner.PostAsJsonAsync($"{Ws}/issues/WEB-1/relations",
            new AddRelationRequest(RelationKind.Duplicates, "WEB-2"), Json.Options, Ct), HttpStatusCode.Created);
        await MoveAsync("WEB-1", IssueState.Done);

        (await _owner.DeleteAsync($"{Ws}/issues/WEB-1/relations/{relation.Id}", Ct)).EnsureSuccessStatusCode();

        (await MailAsync(_jane)).Skip(1).Select(m => m.Subject)
            .ShouldBe(["We're working on your feedback (WEB-1)", "Your feedback is fixed (WEB-1)"]);
    }

    [Fact]
    public async Task A_duplicate_split_before_its_original_still_follows_the_original()
    {
        await ReportAsync((await KeyAsync()).Key);
        await ConfirmAsync(_jane);
        await CreateAsync(new CreateIssueRequest("WEB", "The real bug"));
        await ReadAsync<IssueRelationResponse>(await _owner.PostAsJsonAsync($"{Ws}/issues/WEB-1/relations",
            new AddRelationRequest(RelationKind.Duplicates, "WEB-2"), Json.Options, Ct), HttpStatusCode.Created);
        var start = new DateOnly(2027, 1, 4);
        var one = await SprintAsync("One", start);
        await SprintAsync("Two", start.AddDays(14));
        await ReadAsync<SprintResponse>(await _owner.PostAsync($"{Ws}/sprints/{one.Id}/start", null, Ct));
        foreach (var issue in new[] { "WEB-1", "WEB-2" })
        {
            await ReadAsync<IssueDetail>(await _owner.PatchAsJsonAsync($"{Ws}/issues/{issue}",
                new UpdateIssueRequest(State: IssueState.InProgress, Effort: 8, Sprint: one.Id.ToString()), Json.Options, Ct));
        }

        var closed = await ReadAsync<CloseSprintResponse>(await _owner.PostAsJsonAsync($"{Ws}/sprints/{one.Id}/close",
            new CloseSprintRequest(Items: [new("WEB-1", CloseOutcome.Split, HoursLeft: 3), new("WEB-2", CloseOutcome.Split, HoursLeft: 3)]),
            Json.Options, Ct));
        var continuations = closed.Splits.ToDictionary(s => s.Original, s => s.Continuation);

        await MoveAsync(continuations["WEB-1"], IssueState.Done);
        (await MailAsync(_jane)).Skip(1).Select(m => m.Subject).ShouldBe(["We're working on your feedback (WEB-1)"]);
        await MoveAsync(continuations["WEB-2"], IssueState.Done);
        (await MailAsync(_jane))[^1].Subject.ShouldBe("Your feedback is fixed (WEB-1)");
    }

    [Fact]
    public async Task The_reporter_of_a_duplicate_follows_the_original_under_their_own_reference()
    {
        var key = (await KeyAsync()).Key;
        await ReportAsync(key);
        await ConfirmAsync(_jane);
        await CreateAsync(new CreateIssueRequest("WEB", "The real bug", State: IssueState.InProgress));

        // Marking the duplicate is news when the original is further along; closing the duplicate itself isn't.
        await ReadAsync<IssueRelationResponse>(await _owner.PostAsJsonAsync($"{Ws}/issues/WEB-1/relations",
            new AddRelationRequest(RelationKind.Duplicates, "WEB-2"), Json.Options, Ct), HttpStatusCode.Created);
        await MoveAsync("WEB-1", IssueState.Canceled);
        (await MailAsync(_jane)).Skip(1).Select(m => m.Subject).ShouldBe(["We're working on your feedback (WEB-1)"]);

        await MoveAsync("WEB-2", IssueState.Done);

        var last = (await MailAsync(_jane))[^1];
        last.Subject.ShouldBe("Your feedback is fixed (WEB-1)");
        last.Text.ShouldNotContain("WEB-2");
    }

    [Fact]
    public async Task Work_split_at_a_sprint_close_is_fixed_when_the_continuation_is()
    {
        await ReportAsync((await KeyAsync()).Key);
        await ConfirmAsync(_jane);
        var start = new DateOnly(2027, 1, 4);
        var one = await SprintAsync("One", start);
        await SprintAsync("Two", start.AddDays(14));
        await ReadAsync<SprintResponse>(await _owner.PostAsync($"{Ws}/sprints/{one.Id}/start", null, Ct));
        await ReadAsync<IssueDetail>(await _owner.PatchAsJsonAsync($"{Ws}/issues/WEB-1",
            new UpdateIssueRequest(State: IssueState.InProgress, Effort: 8, Sprint: one.Id.ToString()), Json.Options, Ct));

        var closed = await ReadAsync<CloseSprintResponse>(await _owner.PostAsJsonAsync($"{Ws}/sprints/{one.Id}/close",
            new CloseSprintRequest(Items: [new("WEB-1", CloseOutcome.Split, HoursLeft: 3)]), Json.Options, Ct));
        var continuation = closed.Splits.ShouldHaveSingleItem().Continuation;
        (await MailAsync(_jane)).Skip(1).Select(m => m.Subject).ShouldBe(["We're working on your feedback (WEB-1)"], "the rest of the work goes on");

        await MoveAsync(continuation, IssueState.InProgress);
        await MoveAsync(continuation, IssueState.Done);
        (await MailAsync(_jane)).Skip(2).Select(m => m.Subject).ShouldBe(["Your feedback is fixed (WEB-1)"]);
    }

    [Fact]
    public async Task Deleting_the_continuation_tells_the_reporter_what_became_of_their_own_issue()
    {
        await ReportAsync((await KeyAsync()).Key);
        await ConfirmAsync(_jane);
        await MoveAsync("WEB-1", IssueState.InProgress);
        var rest = await ReadAsync<IssueDetail>(await _owner.PostAsJsonAsync($"{Ws}/issues", new CreateIssueRequest("WEB", "The rest"), Json.Options, Ct), HttpStatusCode.Created);
        // As a sprint split leaves it: the original done, its reports following the rest. Without a sprint, which would block the delete.
        await InDbAsync(async db =>
        {
            await db.FeedbackReports.ExecuteUpdateAsync(s => s.SetProperty(r => r.FollowsIssueId, rest.Id), Ct);
            await db.Issues.Where(i => i.Key == "WEB-1").ExecuteUpdateAsync(s => s.SetProperty(i => i.State, IssueState.Done), Ct);
        });

        await DeleteAsync(rest.Key);

        (await MailAsync(_jane))[^1].Subject.ShouldBe("Your feedback is fixed (WEB-1)");
    }

    [Fact]
    public async Task Deleting_the_original_tells_a_duplicates_reporter_what_became_of_their_own_issue()
    {
        await ReportAsync((await KeyAsync()).Key);
        await ConfirmAsync(_jane);
        var original = await ReadAsync<IssueDetail>(await _owner.PostAsJsonAsync($"{Ws}/issues", new CreateIssueRequest("WEB", "The original"), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<IssueRelationResponse>(await _owner.PostAsJsonAsync($"{Ws}/issues/WEB-1/relations",
            new AddRelationRequest(RelationKind.Duplicates, original.Key), Json.Options, Ct), HttpStatusCode.Created);
        await MoveAsync("WEB-1", IssueState.Done);
        (await MailAsync(_jane)).Count.ShouldBe(1, "they follow the original");

        await DeleteAsync(original.Key);

        (await MailAsync(_jane))[^1].Subject.ShouldBe("Your feedback is fixed (WEB-1)");
    }

    [Fact]
    public async Task Closing_a_sprint_tells_the_reporters_of_the_work_it_finishes()
    {
        await ReportAsync((await KeyAsync()).Key);
        await ConfirmAsync(_jane);
        var sprint = await SprintAsync("One", new DateOnly(2027, 1, 4));
        await ReadAsync<SprintResponse>(await _owner.PostAsync($"{Ws}/sprints/{sprint.Id}/start", null, Ct));
        await ReadAsync<IssueDetail>(await _owner.PatchAsJsonAsync($"{Ws}/issues/WEB-1",
            new UpdateIssueRequest(State: IssueState.Todo, Sprint: sprint.Id.ToString()), Json.Options, Ct));

        await ReadAsync<CloseSprintResponse>(await _owner.PostAsJsonAsync($"{Ws}/sprints/{sprint.Id}/close",
            new CloseSprintRequest(Items: [new("WEB-1", CloseOutcome.Done)]), Json.Options, Ct));

        (await MailAsync(_jane))[^1].Subject.ShouldBe("Your feedback is fixed (WEB-1)");
    }

    [Fact]
    public async Task Moving_a_card_on_the_board_tells_the_reporter_too()
    {
        await ReportAsync((await KeyAsync()).Key);
        await ConfirmAsync(_jane);

        (await _owner.PostAsJsonAsync($"{Ws}/issues/WEB-1/move", new MoveIssueRequest(State: IssueState.InProgress), Json.Options, Ct))
            .EnsureSuccessStatusCode();

        (await MailAsync(_jane))[^1].Subject.ShouldBe("We're working on your feedback (WEB-1)");
    }

    [Fact]
    public async Task Confirming_or_stopping_in_one_workspace_changes_nothing_in_another()
    {
        await ReportAsync((await KeyAsync()).Key);
        var here = (await MailAsync(_jane))[0];
        var (owner, workspace) = (_owner, _workspace);
        (_owner, _workspace, _) = await NewWorkspaceAsync("Other");
        await ReadAsync<ProjectResponse>(await _owner.PostAsJsonAsync($"{Ws}/projects", new CreateProjectRequest("OTH", "Other"), Json.Options, Ct),
            HttpStatusCode.Created);
        await ReportAsync((await KeyAsync("OTH")).Key);
        var there = (await MailAsync(_jane))[1];

        (await PostTokenAsync("confirm", Token("confirm", there))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (_owner, _workspace) = (owner, workspace);
        await MoveAsync("WEB-1", IssueState.InProgress);
        (await MailAsync(_jane)).Count.ShouldBe(2, "confirmed for the other workspace only");

        (await PostTokenAsync("confirm", Token("confirm", here))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await PostTokenAsync("stop", Token("stop", there))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await MoveAsync("WEB-1", IssueState.Done);
        (await MailAsync(_jane)).Skip(2).Select(m => m.Subject)
            .ShouldBe(["We're working on your feedback (WEB-1)", "Your feedback is fixed (WEB-1)"]);
    }

    [Fact]
    public async Task The_emails_are_danish_for_a_danish_page()
    {
        await ReportAsync((await KeyAsync()).Key, locale: "da-DK");
        await ConfirmAsync(_jane);
        await MoveAsync("WEB-1", IssueState.Done);

        var mails = await MailAsync(_jane);
        mails[0].Subject.ShouldBe("Vil du høre nyt om din feedback til shop.example.com?");
        mails[1].Subject.ShouldBe("Din feedback er løst (WEB-1)");
        mails[1].Text.ShouldContain("Stop mails om din feedback");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Feedback_about_kupro_skips_the_confirmation_only_for_a_verified_address(bool verified)
    {
        var key = await KeyAsync(site: OwnSite);
        Factory.Services.GetRequiredService<IOptions<FeedbackOptions>>().Value.Key = key.Key;
        var tester = TestUser.New("Tester");
        var client = Factory.CreateUserClient(tester);
        await GetAsync<OwnFeedbackResponse>(client, Own);
        await InDbAsync(db => db.Users.Where(u => u.Email == tester.Email)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.EmailVerified, verified), Ct));

        var received = await ReadAsync<FeedbackReceived>(
            await client.PostAsJsonAsync(Own, new FeedbackRequest(Text), Json.Options, Ct), HttpStatusCode.Created);

        received.Updates.ShouldBe(verified ? FeedbackNotice.On : FeedbackNotice.Confirm);
        var mail = (await MailAsync(tester.Email.ToLowerInvariant())).ShouldHaveSingleItem();
        mail.Kind.ShouldBe(verified ? EmailKinds.FeedbackStatus : EmailKinds.FeedbackConfirm);
        mail.Text.Contains("You wrote: “The basket is empty”").ShouldBe(verified);
    }

    [Fact]
    public async Task Sending_a_report_again_gives_the_first_reference_also_past_the_hourly_limit()
    {
        var key = (await KeyAsync()).Key;
        var other = (await KeyAsync()).Key;
        var id = Guid.NewGuid();

        var first = await ReportAsync(key, submission: id);
        var again = await ReportAsync(key, submission: id);
        again.ShouldBe(first);

        await ReportAsync(key);
        await ReportAsync(key);
        (await SendAsync(key, Request())).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await ReportAsync(key, submission: id)).ShouldBe(first);
        // The id is the browser's: on another key it is another report.
        (await ReportAsync(other, new FeedbackReporter("u-2"), submission: id)).Reference.ShouldNotBe(first.Reference);
        (await GetAsync<IssuePage>(_owner, $"{Ws}/issues")).Items.Count.ShouldBe(4);
    }

    [Fact]
    public async Task A_new_ref_with_each_report_does_not_get_one_address_past_the_hourly_limit()
    {
        var key = (await KeyAsync()).Key;
        for (var i = 0; i < 3; i++)
        {
            await ReportAsync(key, new FeedbackReporter($"ref-{i}", Email: _jane));
        }

        (await SendAsync(key, Request(new FeedbackReporter("ref-3", Email: _jane)))).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await SendAsync(key, Request(new FeedbackReporter("ref-3")))).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task The_same_report_sent_twice_at_once_is_filed_once()
    {
        var key = (await KeyAsync()).Key;
        var id = Guid.NewGuid();

        var received = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => ReportAsync(key, submission: id)));

        received.Select(r => r.Reference).Distinct().ShouldHaveSingleItem();
        (await GetAsync<IssuePage>(_owner, $"{Ws}/issues")).Items.ShouldHaveSingleItem();
        (await MailAsync(_jane)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task An_export_holds_the_addresses_and_their_choices_but_no_link()
    {
        await ReportAsync((await KeyAsync()).Key);

        using var zip = new MemoryStream();
        await InDbAsync(db => ExportWriter.WriteAsync(zip, db, Factory.Services.GetRequiredService<ObjectStorage>(), DateTimeOffset.UtcNow, Ct));

        zip.Position = 0;
        using var archive = new ZipArchive(zip);
        using var reader = new StreamReader(archive.Entries.Single(e => e.Name == "workspace.json").Open());
        var json = await reader.ReadToEndAsync(Ct);
        JsonElement.Parse(json).GetProperty("feedbackContacts").EnumerateArray().Single().GetProperty("email").GetString().ShouldBe(_jane);
        json.ShouldNotContain("confirmTokenHash", Case.Insensitive);
    }

    private async Task<FeedbackKeyResponse> KeyAsync(string project = "WEB", string site = Site, bool statusEmails = true) =>
        await ReadAsync<FeedbackKeyResponse>(await _owner.PostAsJsonAsync($"{Ws}/feedback/keys",
            new CreateFeedbackKeyRequest("Our secret key name", project, [site], StatusEmails: statusEmails), Json.Options, Ct), HttpStatusCode.Created);

    private async Task<FeedbackKeyResponse> SwitchAsync(Guid key, bool on) =>
        await ReadAsync<FeedbackKeyResponse>(await _owner.PatchAsJsonAsync($"{Ws}/feedback/keys/{key}",
            new UpdateFeedbackKeyRequest(StatusEmails: on), Json.Options, Ct));

    private FeedbackRequest Request(FeedbackReporter? reporter = null, string locale = "en-GB", Guid? submission = null) => new(Text,
        Context: new FeedbackContext(Locale: locale), Reporter: reporter ?? new FeedbackReporter("u-42", "Jane", _jane), SubmissionId: submission);

    private async Task<FeedbackReceived> ReportAsync(string key, FeedbackReporter? reporter = null, string locale = "en-GB", Guid? submission = null) =>
        await ReadAsync<FeedbackReceived>(await SendAsync(key, Request(reporter, locale, submission)), HttpStatusCode.Created);

    private async Task<HttpResponseMessage> SendAsync(string key, FeedbackRequest request, WebApplicationFactory<Program>? app = null)
    {
        using var anonymous = (app ?? Factory).CreateClient();
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/v1/feedback")
        {
            Content = JsonContent.Create(request, options: Json.Options),
            Headers = { { FeedbackIntakeService.KeyHeader, key }, { "Origin", Site } },
        };
        var response = await anonymous.SendAsync(message, Ct);
        await response.Content.LoadIntoBufferAsync(Ct);
        return response;
    }

    private async Task<HttpResponseMessage> PostTokenAsync(string step, string token)
    {
        using var anonymous = Factory.CreateClient();
        return await anonymous.PostAsJsonAsync($"/api/v1/feedback/emails/{step}", new FeedbackLinkRequest(token), Json.Options, Ct);
    }

    /// <summary>Presses the button behind the newest confirmation link sent to this address.</summary>
    private async Task ConfirmAsync(string address) =>
        (await PostTokenAsync("confirm", Token("confirm", (await MailAsync(address)).Last(m => m.Kind == EmailKinds.FeedbackConfirm))))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

    private async Task MoveAsync(string issue, IssueState state) =>
        await ReadAsync<IssueDetail>(await _owner.PatchAsJsonAsync($"{Ws}/issues/{issue}", new UpdateIssueRequest(State: state), Json.Options, Ct));

    private async Task CreateAsync(CreateIssueRequest request) =>
        await ReadAsync<IssueDetail>(await _owner.PostAsJsonAsync($"{Ws}/issues", request, Json.Options, Ct), HttpStatusCode.Created);

    private async Task<SprintResponse> SprintAsync(string name, DateOnly start) =>
        await ReadAsync<SprintResponse>(await _owner.PostAsJsonAsync($"{Ws}/sprints",
            new CreateSprintRequest("WEB", name, start, start.AddDays(11)), Json.Options, Ct), HttpStatusCode.Created);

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
        await InDbAsync(async db =>
        {
            foreach (var row in await db.OutboxMessages.AsNoTracking().Where(m => m.Target == address).OrderBy(m => m.Id).ToListAsync(Ct))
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
