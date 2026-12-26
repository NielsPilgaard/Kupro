using System.Net;
using Kupro.Api.Data;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Comments;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Sprints;
using Kupro.Api.Features.Time;
using Kupro.Api.Features.Tokens;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Kupro.Tests.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kupro.Tests.Features;

/// <summary>
/// Task 015: the meeting agent. No model is configured in tests, so the offline keyword extractor turns clear commands
/// into proposals; matching, approval, full auto and undo are the real code paths.
/// </summary>
public sealed class MeetingTests(PostgresFixture postgres) : ApiTestBase(postgres)
{
    private HttpClient _client = null!;
    private WorkspaceSummary _workspace = null!;
    private SprintResponse _next = null!;
    private string Ws => $"/api/v1/workspaces/{_workspace.Slug}";

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        (_client, _workspace, _) = await NewWorkspaceAsync();
        await ReadAsync<ProjectResponse>(await _client.PostAsJsonAsync($"{Ws}/projects", new CreateProjectRequest("KUP", "Kupro"), Json.Options, Ct),
            HttpStatusCode.Created);
        foreach (var title in new[] { "Render delivery plan", "Login bug on Safari", "Login bug on Firefox" })
        {
            await ReadAsync<IssueDetail>(await _client.PostAsJsonAsync($"{Ws}/issues", new CreateIssueRequest("KUP", title, State: IssueState.Todo), Json.Options, Ct),
                HttpStatusCode.Created);
        }

        _next = await ReadAsync<SprintResponse>(await _client.PostAsJsonAsync($"{Ws}/sprints",
            new CreateSprintRequest("KUP", "Sprint 15", new DateOnly(2026, 10, 19), new DateOnly(2026, 10, 30)), Json.Options, Ct), HttpStatusCode.Created);
    }

    [Fact]
    public async Task Suggest_mode_proposes_a_grouped_diff_and_changes_nothing_until_approved()
    {
        var meeting = await StartAsync();

        var heard = await SayAsync(meeting, "Okay, let's move kup 1 to the next sprint, we won't make it this week.");

        var proposal = heard.Proposals.ShouldHaveSingleItem();
        proposal.Issue!.Key.ShouldBe("KUP-1");
        proposal.Operation.ShouldBe(ProposalOperation.Sprint);
        proposal.ValueDisplay.ShouldBe("Sprint 15");
        proposal.Before.ShouldBe("none");
        proposal.Snippet!.ShouldContain("KUP-1 to the next sprint");
        proposal.Status.ShouldBe(ProposalStatus.Pending);
        (await IssueAsync("KUP-1")).SprintId.ShouldBeNull();

        var result = (await ReviewAsync(meeting, new ProposalReview(proposal.Id, ReviewDecision.Approve))).ShouldHaveSingleItem();

        result.Error.ShouldBeNull();
        result.Proposal.Status.ShouldBe(ProposalStatus.Applied);
        (await IssueAsync("KUP-1")).SprintId.ShouldBe(_next.Id);
    }

    [Fact]
    public async Task Applied_changes_show_the_agent_the_meeting_and_the_snippet_in_the_activity_feed()
    {
        var meeting = await StartAsync();
        var proposal = (await SayAsync(meeting, "KUP-1 is done.")).Proposals.ShouldHaveSingleItem();
        await ReviewAsync(meeting, new ProposalReview(proposal.Id, ReviewDecision.Approve));

        var feed = await GetAsync<List<FeedItem>>(_client, $"{Ws}/issues/KUP-1/activity");

        var change = feed.Last();
        change.Actor.Name.ShouldBe(MeetingService.AgentName);
        change.Via.ShouldBe(Surface.Meeting);
        change.Changes.ShouldContain(c => c.Field == "state" && c.To == "done");
        change.Meeting!.MeetingId.ShouldBe(meeting.Id);
        change.Meeting.Snippet.ShouldBe("KUP-1 is done");
        change.Meeting.ApprovedBy!.Kind.ShouldBe(MemberKind.Human);
    }

    [Fact]
    public async Task Edit_and_reject_work_per_proposal()
    {
        var meeting = await StartAsync();
        var proposals = (await SayAsync(meeting, "Move KUP-1 to review. Estimate KUP-2 at 2 days.")).Proposals;
        var state = proposals.Single(p => p.Operation == ProposalOperation.State);
        var estimate = proposals.Single(p => p.Operation == ProposalOperation.Estimate);
        estimate.Value.ShouldBe("16");

        var results = await ReviewAsync(meeting,
            new ProposalReview(state.Id, ReviewDecision.Approve, Value: "inProgress"),
            new ProposalReview(estimate.Id, ReviewDecision.Reject));

        results[0].Proposal.Edited.ShouldBeTrue();
        (await IssueAsync("KUP-1")).State.ShouldBe(IssueState.InProgress);
        results[1].Proposal.Status.ShouldBe(ProposalStatus.Rejected);
        (await IssueAsync("KUP-2")).Effort.ShouldBeNull();
    }

    [Fact]
    public async Task A_vague_reference_with_several_matches_asks_which_issue_and_never_auto_applies()
    {
        await EnableFullAutoAsync();
        var meeting = await StartAsync(MeetingMode.FullAuto);

        var proposal = (await SayAsync(meeting, "The login bug is done.")).Proposals.ShouldHaveSingleItem();

        proposal.NeedsIssue.ShouldBeTrue();
        proposal.Status.ShouldBe(ProposalStatus.Pending);
        proposal.Candidates.Select(c => c.Key).ShouldBe(["KUP-2", "KUP-3"], ignoreOrder: true);
        (await ReviewAsync(meeting, new ProposalReview(proposal.Id, ReviewDecision.Approve)))[0].Error!.Code.ShouldBe("issue_required");

        var picked = await ReviewAsync(meeting, new ProposalReview(proposal.Id, ReviewDecision.Approve, Issue: "KUP-3"));

        picked[0].Proposal.Status.ShouldBe(ProposalStatus.Applied);
        (await IssueAsync("KUP-3")).State.ShouldBe(IssueState.Done);
        (await IssueAsync("KUP-2")).State.ShouldBe(IssueState.Todo);
    }

    [Fact]
    public async Task Full_auto_applies_safe_proposals_at_once_and_undo_reverts_them()
    {
        await EnableFullAutoAsync();
        var meeting = await StartAsync(MeetingMode.FullAuto);

        var heard = await SayAsync(meeting, "Move KUP-1 to the next sprint. Create a task for flaky search test. Cancel KUP-2.");

        var sprint = heard.Proposals.Single(p => p.Operation == ProposalOperation.Sprint);
        sprint.Status.ShouldBe(ProposalStatus.Applied);
        sprint.AutoApplied.ShouldBeTrue();
        (await IssueAsync("KUP-1")).SprintId.ShouldBe(_next.Id);
        heard.Proposals.Single(p => p.Operation == ProposalOperation.CreateIssue).Status.ShouldBe(ProposalStatus.Pending);
        heard.Proposals.Single(p => p.Value == "canceled").Status.ShouldBe(ProposalStatus.Pending, "destructive changes wait");

        var undone = await ReadAsync<ProposalResponse>(await _client.PostAsync($"{Ws}/meetings/{meeting.Id}/proposals/{sprint.Id}/undo", null, Ct));

        undone.Status.ShouldBe(ProposalStatus.Undone);
        (await IssueAsync("KUP-1")).SprintId.ShouldBeNull();
    }

    /// <summary>Task 082: a key that isn't here is not found. Searching for it would turn up the issue that mentions it.</summary>
    [Theory]
    [InlineData("KUP-99 is done.")]
    [InlineData("The KUP-99 issue is done.")]
    [InlineData("The follow up on KUP-99 is done.")]
    public async Task Full_auto_changes_nothing_for_a_key_that_does_not_exist_even_when_an_issue_mentions_it(string said)
    {
        await EnableFullAutoAsync();
        await ReadAsync<IssueDetail>(await _client.PostAsJsonAsync($"{Ws}/issues",
            new CreateIssueRequest("KUP", "Follow up on KUP-99 issue", State: IssueState.Todo), Json.Options, Ct), HttpStatusCode.Created);
        var meeting = await StartAsync(MeetingMode.FullAuto);

        (await SayAsync(meeting, said)).Proposals.ShouldBeEmpty();

        (await IssueAsync("KUP-4")).State.ShouldBe(IssueState.Todo);
    }

    [Fact]
    public async Task Next_sprint_for_an_issue_in_another_project_is_that_projects_next_sprint()
    {
        await EnableFullAutoAsync();
        await ReadAsync<ProjectResponse>(await _client.PostAsJsonAsync($"{Ws}/projects", new CreateProjectRequest("OPS", "Operations"), Json.Options, Ct),
            HttpStatusCode.Created);
        await ReadAsync<IssueDetail>(await _client.PostAsJsonAsync($"{Ws}/issues", new CreateIssueRequest("OPS", "Rotate keys", State: IssueState.Todo), Json.Options, Ct),
            HttpStatusCode.Created);
        var next = await ReadAsync<SprintResponse>(await _client.PostAsJsonAsync($"{Ws}/sprints",
            new CreateSprintRequest("OPS", "Ops 1", new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 13)), Json.Options, Ct), HttpStatusCode.Created);
        var later = await ReadAsync<SprintResponse>(await _client.PostAsJsonAsync($"{Ws}/sprints",
            new CreateSprintRequest("OPS", "Ops 2", new DateOnly(2026, 11, 16), new DateOnly(2026, 11, 27)), Json.Options, Ct), HttpStatusCode.Created);

        var applied = (await SayAsync(await StartAsync(MeetingMode.FullAuto), "Move OPS-1 to the next sprint.")).Proposals.ShouldHaveSingleItem();

        (applied.ValueDisplay, applied.Status).ShouldBe(("Ops 1", ProposalStatus.Applied));
        (await IssueAsync("OPS-1")).SprintId.ShouldBe(next.Id);

        // The value typed in the panel is read in the issue's project too.
        (await _client.PatchAsJsonAsync($"{Ws}/issues/OPS-1", new UpdateIssueRequest(Clear: [IssueField.Sprint]), Json.Options, Ct)).EnsureSuccessStatusCode();
        var suggest = await StartAsync();
        var waiting = (await SayAsync(suggest, "Move OPS-1 to the next sprint.")).Proposals.ShouldHaveSingleItem();
        (await ReviewAsync(suggest, new ProposalReview(waiting.Id, ReviewDecision.Approve, Value: "Ops 2")))[0].Error.ShouldBeNull();
        (await IssueAsync("OPS-1")).SprintId.ShouldBe(later.Id);
    }

    [Fact]
    public async Task A_clearly_heard_new_issue_keeps_its_confidence_and_still_waits_in_full_auto()
    {
        await EnableFullAutoAsync();

        var proposal = (await SayAsync(await StartAsync(MeetingMode.FullAuto), "Create a task for flaky search test.")).Proposals.ShouldHaveSingleItem();

        proposal.Confidence.ShouldBeGreaterThanOrEqualTo(MeetingService.AutoApplyConfidence);
        proposal.NeedsIssue.ShouldBeFalse();
        proposal.Status.ShouldBe(ProposalStatus.Pending);
    }

    [Fact]
    public async Task Undo_refuses_when_someone_changed_the_field_since_and_undo_meeting_reverts_the_rest()
    {
        var meeting = await StartAsync();
        var proposals = (await SayAsync(meeting, "KUP-1 is done. Assign KUP-2 to me.")).Proposals;
        await ReviewAsync(meeting, proposals.Select(p => new ProposalReview(p.Id, ReviewDecision.Approve)).ToArray());
        (await _client.PatchAsJsonAsync($"{Ws}/issues/KUP-1", new UpdateIssueRequest(State: IssueState.InReview), Json.Options, Ct)).EnsureSuccessStatusCode();

        var state = proposals.Single(p => p.Operation == ProposalOperation.State);
        await ShouldBeProblemAsync(await _client.PostAsync($"{Ws}/meetings/{meeting.Id}/proposals/{state.Id}/undo", null, Ct),
            HttpStatusCode.Conflict, "changed_since_applied");

        var all = await ReadAsync<List<ProposalReviewResult>>(await _client.PostAsync($"{Ws}/meetings/{meeting.Id}/undo", null, Ct));

        all.Single(r => r.Proposal.Operation == ProposalOperation.Assignee).Proposal.Status.ShouldBe(ProposalStatus.Undone);
        all.Single(r => r.Proposal.Operation == ProposalOperation.State).Error!.Code.ShouldBe("changed_since_applied");
        (await IssueAsync("KUP-2")).Assignee.ShouldBeNull();
        (await IssueAsync("KUP-1")).State.ShouldBe(IssueState.InReview);
    }

    [Fact]
    public async Task Undoing_a_new_issue_nobody_touched_deletes_it_and_the_meeting_still_lists_it()
    {
        var (meeting, created) = await CreatedAsync();

        var undone = await ReadAsync<ProposalResponse>(await UndoAsync(meeting, created, HttpStatusCode.OK));

        undone.Status.ShouldBe(ProposalStatus.Undone);
        undone.Issue.ShouldBeNull();
        (await _client.GetAsync($"{Ws}/issues/KUP-4", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var listed = (await GetAsync<List<ProposalResponse>>(_client, $"{Ws}/meetings/{meeting.Id}/proposals")).ShouldHaveSingleItem();
        (listed.Id, listed.Status, listed.Issue).ShouldBe((created.Id, ProposalStatus.Undone, null));
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("comment")]
    [InlineData("subIssue")]
    [InlineData("relation")]
    [InlineData("time")]
    public async Task Undoing_a_new_issue_someone_worked_on_cancels_it(string work)
    {
        var (meeting, created) = await CreatedAsync();
        var key = created.Issue!.Key;
        (await _client.PatchAsJsonAsync(Ws, new UpdateWorkspaceRequest(TimeRegistration: true), Json.Options, Ct)).EnsureSuccessStatusCode();
        using var worked = work switch
        {
            "edit" => await _client.PatchAsJsonAsync($"{Ws}/issues/{key}", new UpdateIssueRequest(Priority: IssuePriority.High), Json.Options, Ct),
            "comment" => await _client.PostAsJsonAsync($"{Ws}/issues/{key}/comments", new CommentRequest("On it"), Json.Options, Ct),
            "subIssue" => await AddUnderAsync(key),
            "relation" => await _client.PostAsJsonAsync($"{Ws}/issues/KUP-1/relations", new AddRelationRequest(RelationKind.Blocks, key), Json.Options, Ct),
            _ => await _client.PostAsJsonAsync($"{Ws}/time", new LogTimeRequest(key, 30), Json.Options, Ct),
        };
        worked.IsSuccessStatusCode.ShouldBeTrue(await worked.Content.ReadAsStringAsync(Ct));

        var undone = await ReadAsync<ProposalResponse>(await UndoAsync(meeting, created, HttpStatusCode.OK));

        undone.Status.ShouldBe(ProposalStatus.Undone);
        undone.Issue!.Key.ShouldBe(key);
        (await IssueAsync(key)).State.ShouldBe(IssueState.Canceled);
    }

    [Fact]
    public async Task Undoing_a_whole_meeting_deletes_the_issue_it_created_and_then_changed()
    {
        var (meeting, created) = await CreatedAsync();
        var later = (await SayAsync(meeting, "KUP-4 is done. KUP-1 is done.")).Proposals.Where(p => p.Operation == ProposalOperation.State).ToList();
        later.Count.ShouldBe(2);
        (await ReviewAsync(meeting, [.. later.Select(p => new ProposalReview(p.Id, ReviewDecision.Approve))])).ShouldAllBe(r => r.Error == null);

        var all = await ReadAsync<List<ProposalReviewResult>>(await _client.PostAsync($"{Ws}/meetings/{meeting.Id}/undo", null, Ct));

        all.ShouldAllBe(r => r.Error == null && r.Proposal.Status == ProposalStatus.Undone);
        all.Select(r => r.Proposal.Id).ShouldContain(created.Id);
        (await _client.GetAsync($"{Ws}/issues/KUP-4", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await IssueAsync("KUP-1")).State.ShouldBe(IssueState.Todo);
        (await GetAsync<List<ProposalResponse>>(_client, $"{Ws}/meetings/{meeting.Id}/proposals")).ShouldAllBe(p => p.Status == ProposalStatus.Undone);
    }

    [Fact]
    public async Task Undoing_a_new_issue_closes_what_the_meeting_still_proposed_for_it()
    {
        var (meeting, created) = await CreatedAsync();
        var waiting = (await SayAsync(meeting, "KUP-4 is done.")).Proposals.ShouldHaveSingleItem();

        await UndoAsync(meeting, created, HttpStatusCode.OK);

        var left = (await GetAsync<List<ProposalResponse>>(_client, $"{Ws}/meetings/{meeting.Id}/proposals")).Single(p => p.Id == waiting.Id);
        (left.Status, left.Issue).ShouldBe((ProposalStatus.Rejected, null));
    }

    [Fact]
    public async Task A_new_issue_is_created_by_whoever_started_the_meeting_and_no_other_member_may_delete_it()
    {
        var starter = await JoinAsync("Starter");
        var approver = await JoinAsync("Approver");
        await CreatedAsync(starter, approver);

        (await IssueAsync("KUP-4")).CreatedBy.Name.ShouldBe("Starter");
        await ShouldBeProblemAsync(await approver.DeleteAsync($"{Ws}/issues/KUP-4", Ct), HttpStatusCode.Forbidden, "not_issue_creator");
        (await starter.DeleteAsync($"{Ws}/issues/KUP-4", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    /// <summary>A sub-issue alone: the edit that lets the task hold one is an edit of its own, so it goes around the API.</summary>
    private async Task<HttpResponseMessage> AddUnderAsync(string key)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<WorkspaceContext>().SetForSystem(_workspace.Id);
        await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>().CreateDbContextAsync(Ct);
        var parent = await db.Issues.Where(i => i.Key == key).Select(i => i.Id).SingleAsync(Ct);
        await db.Issues.Where(i => i.Key == "KUP-1").ExecuteUpdateAsync(s => s.SetProperty(i => i.ParentId, parent), Ct);
        return new HttpResponseMessage(HttpStatusCode.OK);
    }

    /// <summary>A meeting that created KUP-4; the Owner started it and approved that unless said otherwise.</summary>
    private async Task<(MeetingResponse Meeting, ProposalResponse Created)> CreatedAsync(HttpClient? starter = null, HttpClient? approver = null)
    {
        var meeting = await StartAsync(client: starter);
        var proposal = (await SayAsync(meeting, "Create a task for flaky search test.")).Proposals.ShouldHaveSingleItem();
        var reviewed = await ReadAsync<List<ProposalReviewResult>>(await (approver ?? _client).PostAsJsonAsync($"{Ws}/meetings/{meeting.Id}/proposals/review",
            new ReviewProposalsRequest([new ProposalReview(proposal.Id, ReviewDecision.Approve)]), Json.Options, Ct));
        var created = reviewed.ShouldHaveSingleItem().Proposal;
        created.Issue!.Key.ShouldBe("KUP-4");
        return (meeting, created);
    }

    private async Task<HttpClient> JoinAsync(string name)
    {
        var user = TestUser.New(name);
        var client = Factory.CreateUserClient(user);
        var invited = await ReadAsync<MemberResponse>(await _client.PostAsJsonAsync($"{Ws}/members",
            new InviteMemberRequest(user.Email, WorkspaceRole.Member), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<WorkspaceSummary>(await client.PostAsync($"/api/v1/invites/{invited.Id}/accept", null, Ct));
        return client;
    }

    [Fact]
    public async Task A_rename_waits_for_approval_can_be_edited_and_is_undone_unless_someone_renamed_since()
    {
        await EnableFullAutoAsync();
        var meeting = await StartAsync(MeetingMode.FullAuto);

        var proposal = (await SayAsync(meeting, "Let's rename KUP-1 to Render the plan faster.")).Proposals.ShouldHaveSingleItem();

        proposal.Operation.ShouldBe(ProposalOperation.Title);
        (proposal.BeforeDisplay, proposal.ValueDisplay).ShouldBe(("Render delivery plan", "Render the plan faster"));
        proposal.Status.ShouldBe(ProposalStatus.Pending, "free text from a transcript never applies on its own (task 057 D3)");
        (await SayAsync(meeting, "Rename KUP-1 to Render the plan even faster.")).Proposals.ShouldBeEmpty("almost the same title");
        (await SayAsync(meeting, "Rename KUP-1 to Render delivery plan.")).Proposals.ShouldBeEmpty("it is called that already");

        await ReviewAsync(meeting, new ProposalReview(proposal.Id, ReviewDecision.Approve, Value: " Render plans\n faster "));
        (await IssueAsync("KUP-1")).Title.ShouldBe("Render plans faster");
        await UndoAsync(meeting, proposal, HttpStatusCode.OK);
        (await IssueAsync("KUP-1")).Title.ShouldBe("Render delivery plan");

        var second = (await SayAsync(meeting, "Omdøb KUP-2 til Safari-login.")).Proposals.ShouldHaveSingleItem();
        await ReviewAsync(meeting, new ProposalReview(second.Id, ReviewDecision.Approve));
        (await _client.PatchAsJsonAsync($"{Ws}/issues/KUP-2", new UpdateIssueRequest(Title: "Mine"), Json.Options, Ct)).EnsureSuccessStatusCode();
        await ShouldBeProblemAsync(await UndoAsync(meeting, second, HttpStatusCode.Conflict), HttpStatusCode.Conflict, "changed_since_applied");
        (await IssueAsync("KUP-2")).Title.ShouldBe("Mine");
    }

    [Fact]
    public async Task An_applied_rename_no_longer_stands_for_a_repeat_once_someone_renamed_the_issue_since()
    {
        var meeting = await StartAsync();
        var first = (await SayAsync(meeting, "Rename KUP-1 to Faster plan.")).Proposals.ShouldHaveSingleItem();
        await ReviewAsync(meeting, new ProposalReview(first.Id, ReviewDecision.Approve));
        (await SayAsync(meeting, "Rename KUP-1 to Faster plan.")).Proposals.ShouldBeEmpty("it is called that already");

        (await _client.PatchAsJsonAsync($"{Ws}/issues/KUP-1", new UpdateIssueRequest(Title: "Slow plan"), Json.Options, Ct)).EnsureSuccessStatusCode();

        var again = (await SayAsync(meeting, "Rename KUP-1 to Faster plan.")).Proposals.ShouldHaveSingleItem();
        (again.BeforeDisplay, again.ValueDisplay).ShouldBe(("Slow plan", "Faster plan"));
    }

    [Theory]
    [InlineData(ProposalOperation.Title)]
    [InlineData(ProposalOperation.CreateIssue)]
    [InlineData(ProposalOperation.CreateSprint)]
    public async Task Full_auto_cannot_be_allowed_to_write_titles(ProposalOperation operation) =>
        await ShouldBeProblemAsync(await _client.PatchAsJsonAsync($"{Ws}/meeting-settings",
            new UpdateMeetingSettingsRequest(FullAutoOperations: [ProposalOperation.State, operation]), Json.Options, Ct),
            HttpStatusCode.BadRequest, "invalid_operation");

    [Fact]
    public async Task Only_owners_enable_full_auto_and_the_settings_show_suggest_mode_stats()
    {
        await ShouldBeProblemAsync(await _client.PostAsJsonAsync($"{Ws}/meetings", new StartMeetingRequest("KUP", Mode: MeetingMode.FullAuto), Json.Options, Ct),
            HttpStatusCode.Forbidden, "full_auto_disabled");
        var agent = Factory.CreateBearerClient((await NewTokenAsync(_client, new("bot", ApiTokenKind.Agent, "bot", null, _workspace.Slug))).Secret);
        (await agent.PatchAsJsonAsync($"{Ws}/meeting-settings", new UpdateMeetingSettingsRequest(FullAutoEnabled: true), Json.Options, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var meeting = await StartAsync();
        var proposals = (await SayAsync(meeting, "KUP-1 is done. KUP-2 is done. Move KUP-3 to review.")).Proposals;
        await ReviewAsync(meeting,
            new ProposalReview(proposals[0].Id, ReviewDecision.Approve),
            new ProposalReview(proposals[1].Id, ReviewDecision.Approve, Value: "inReview"),
            new ProposalReview(proposals[2].Id, ReviewDecision.Reject));

        var settings = await GetAsync<MeetingSettingsResponse>(_client, $"{Ws}/meeting-settings");

        settings.FullAutoEnabled.ShouldBeFalse();
        settings.Stats.ShouldNotContain(s => s.Operation == ProposalOperation.CreateSprint);
        settings.Stats.Single(s => s.Operation == ProposalOperation.State).ShouldBe(new OperationStats(ProposalOperation.State, 3, 1, 1, 1));
        (await GetAsync<MeetingResponse>(_client, $"{Ws}/meetings/{meeting.Id}")).Counts.ShouldBe(new MeetingCounts(0, 2, 1, 0));
    }

    [Fact]
    public async Task Two_microphones_hearing_the_same_sentence_make_one_proposal()
    {
        var meeting = await StartAsync();
        const string sentence = "Move KUP-1 to the next sprint. Create a task for flaky search test.";

        var heard = await Task.WhenAll(SayAsync(meeting, sentence), SayAsync(meeting, sentence));

        heard.Sum(h => h.Proposals.Count).ShouldBe(2);
        (await SayAsync(meeting, "Create a new task for the flaky search test.")).Proposals.ShouldBeEmpty("similar wording");
        (await SayAsync(meeting, "Move KUP-1 to review.")).Proposals.ShouldHaveSingleItem("a different change");
    }

    [Fact]
    public async Task A_rejected_proposal_can_be_proposed_again()
    {
        var meeting = await StartAsync();
        var first = (await SayAsync(meeting, "KUP-1 is done.")).Proposals.ShouldHaveSingleItem();
        await ReviewAsync(meeting, new ProposalReview(first.Id, ReviewDecision.Reject));

        (await SayAsync(meeting, "KUP-1 is done.")).Proposals.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Danish_meetings_work()
    {
        var meeting = await StartAsync(language: "da");

        var proposals = (await SayAsync(meeting, "Vi flytter KUP-1 til næste sprint, og KUP-2 er færdig.")).Proposals;

        proposals.Select(p => (p.Issue!.Key, p.Operation, p.ValueDisplay)).ShouldBe(
            [("KUP-1", ProposalOperation.Sprint, "Sprint 15"), ("KUP-2", ProposalOperation.State, "done")], ignoreOrder: true);
    }

    [Fact]
    public async Task Paused_and_ended_meetings_stop_listening()
    {
        var meeting = await StartAsync();
        await ReadAsync<MeetingResponse>(await _client.PatchAsJsonAsync($"{Ws}/meetings/{meeting.Id}", new UpdateMeetingRequest(State: MeetingState.Paused), Json.Options, Ct));

        await ShouldBeProblemAsync(await _client.PostAsJsonAsync($"{Ws}/meetings/{meeting.Id}/transcript", new TranscriptRequest("KUP-1 is done"), Json.Options, Ct),
            HttpStatusCode.Conflict, "meeting_not_live");

        var ended = await ReadAsync<MeetingResponse>(await _client.PatchAsJsonAsync($"{Ws}/meetings/{meeting.Id}", new UpdateMeetingRequest(State: MeetingState.Ended), Json.Options, Ct));
        ended.EndedAt.ShouldNotBeNull();
        await ShouldBeProblemAsync(await _client.PatchAsJsonAsync($"{Ws}/meetings/{meeting.Id}", new UpdateMeetingRequest(State: MeetingState.Live), Json.Options, Ct),
            HttpStatusCode.Conflict, "meeting_ended");
    }

    [Fact]
    public async Task Other_workspaces_cannot_see_a_meeting()
    {
        var meeting = await StartAsync();
        var (other, otherWorkspace, _) = await NewWorkspaceAsync("Other");

        (await other.GetAsync($"/api/v1/workspaces/{otherWorkspace.Slug}/meetings/{meeting.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await other.GetAsync($"{Ws}/meetings/{meeting.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Transcripts_are_deleted_when_the_meeting_ends()
    {
        var meeting = await StartAsync();
        var proposal = (await SayAsync(meeting, "KUP-1 is done.")).Proposals.ShouldHaveSingleItem();
        (await GetAsync<List<TranscriptSegmentResponse>>(_client, $"{Ws}/meetings/{meeting.Id}/transcript")).ShouldNotBeEmpty();

        await ReadAsync<MeetingResponse>(await _client.PatchAsJsonAsync($"{Ws}/meetings/{meeting.Id}", new UpdateMeetingRequest(State: MeetingState.Ended), Json.Options, Ct));

        (await GetAsync<List<TranscriptSegmentResponse>>(_client, $"{Ws}/meetings/{meeting.Id}/transcript")).ShouldBeEmpty();
        (await GetAsync<List<ProposalResponse>>(_client, $"{Ws}/meetings/{meeting.Id}/proposals")).Single(p => p.Id == proposal.Id).Snippet.ShouldBeNull();
    }

    [Fact]
    public async Task Transcripts_of_a_meeting_nobody_ends_are_deleted_after_a_day()
    {
        var meeting = await StartAsync();
        var proposal = (await SayAsync(meeting, "KUP-1 is done.")).Proposals.ShouldHaveSingleItem();

        await PurgeAsync(DateTimeOffset.UtcNow.AddHours(23));
        (await GetAsync<List<TranscriptSegmentResponse>>(_client, $"{Ws}/meetings/{meeting.Id}/transcript")).ShouldNotBeEmpty();

        await PurgeAsync(DateTimeOffset.UtcNow.AddDays(2));
        (await GetAsync<List<TranscriptSegmentResponse>>(_client, $"{Ws}/meetings/{meeting.Id}/transcript")).ShouldBeEmpty();
        (await GetAsync<List<ProposalResponse>>(_client, $"{Ws}/meetings/{meeting.Id}/proposals")).Single(p => p.Id == proposal.Id).Snippet.ShouldBeNull();
    }

    [Fact]
    public async Task Transcripts_are_kept_for_the_configured_days()
    {
        (await GetAsync<MeetingSettingsResponse>(_client, $"{Ws}/meeting-settings")).TranscriptRetentionDays.ShouldBe(0);
        await ReadAsync<MeetingSettingsResponse>(await _client.PatchAsJsonAsync($"{Ws}/meeting-settings",
            new UpdateMeetingSettingsRequest(TranscriptRetentionDays: 30), Json.Options, Ct));
        var meeting = await StartAsync();
        var proposal = (await SayAsync(meeting, "KUP-1 is done.")).Proposals.ShouldHaveSingleItem();
        await ReadAsync<MeetingResponse>(await _client.PatchAsJsonAsync($"{Ws}/meetings/{meeting.Id}", new UpdateMeetingRequest(State: MeetingState.Ended), Json.Options, Ct));

        await PurgeAsync(DateTimeOffset.UtcNow.AddDays(29));
        (await GetAsync<List<TranscriptSegmentResponse>>(_client, $"{Ws}/meetings/{meeting.Id}/transcript")).ShouldNotBeEmpty();

        await PurgeAsync(DateTimeOffset.UtcNow.AddDays(31));
        (await GetAsync<List<TranscriptSegmentResponse>>(_client, $"{Ws}/meetings/{meeting.Id}/transcript")).ShouldBeEmpty();
        (await GetAsync<List<ProposalResponse>>(_client, $"{Ws}/meetings/{meeting.Id}/proposals")).Single(p => p.Id == proposal.Id).Snippet.ShouldBeNull();
    }

    [Fact]
    public async Task A_failing_model_keeps_the_utterance_and_falls_back_to_keywords()
    {
        await using var factory = Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton<IProposalExtractor, FailingExtractor>();
            s.PostConfigure<MeetingAgentOptions>(o => o.Extraction = new ModelRoute { Endpoint = "https://llm.test/v1", Model = "m", ApiKey = "k" });
        }));
        var meeting = await StartAsync();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = _client.DefaultRequestHeaders.Authorization;

        var heard = await ReadAsync<TranscriptResult>(await client.PostAsJsonAsync($"{Ws}/meetings/{meeting.Id}/transcript",
            new TranscriptRequest("KUP-1 is done."), Json.Options, Ct));

        heard.Proposals.ShouldHaveSingleItem().Operation.ShouldBe(ProposalOperation.State);
        (await GetAsync<List<TranscriptSegmentResponse>>(_client, $"{Ws}/meetings/{meeting.Id}/transcript")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Without_a_budget_there_are_no_limits()
    {
        var meeting = await StartAsync();

        var heard = await SayAsync(meeting, "KUP-1 is done.");

        heard.Extractor.ShouldBe(ExtractorKind.Keyword, "no model in tests");
        heard.BudgetSpent.ShouldBeFalse();
        (await GetAsync<MeetingSettingsResponse>(_client, $"{Ws}/meeting-settings")).Usage.ShouldBeNull();
    }

    private sealed class FailingExtractor : IProposalExtractor
    {
        public Task<Extraction> ExtractAsync(ExtractionContext context, ModelRoute route, CancellationToken ct) =>
            throw new HttpRequestException("model vendor unavailable");
    }

    private async Task PurgeAsync(DateTimeOffset now)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>().CreateDbContextAsync(Ct);
        await MeetingService.PurgeExpiredTranscriptsAsync(db, now, Ct);
    }

    private async Task<MeetingResponse> StartAsync(MeetingMode? mode = null, string language = "en", HttpClient? client = null) =>
        await ReadAsync<MeetingResponse>(await (client ?? _client).PostAsJsonAsync($"{Ws}/meetings",
            new StartMeetingRequest("KUP", MeetingType.Standup, mode, language), Json.Options, Ct), HttpStatusCode.Created);

    private async Task<TranscriptResult> SayAsync(MeetingResponse meeting, string text) =>
        await ReadAsync<TranscriptResult>(await _client.PostAsJsonAsync($"{Ws}/meetings/{meeting.Id}/transcript", new TranscriptRequest(text), Json.Options, Ct));

    private async Task<List<ProposalReviewResult>> ReviewAsync(MeetingResponse meeting, params ProposalReview[] items) =>
        await ReadAsync<List<ProposalReviewResult>>(await _client.PostAsJsonAsync($"{Ws}/meetings/{meeting.Id}/proposals/review",
            new ReviewProposalsRequest(items), Json.Options, Ct));

    private async Task<HttpResponseMessage> UndoAsync(MeetingResponse meeting, ProposalResponse proposal, HttpStatusCode expected)
    {
        var response = await _client.PostAsync($"{Ws}/meetings/{meeting.Id}/proposals/{proposal.Id}/undo", null, Ct);
        response.StatusCode.ShouldBe(expected);
        return response;
    }

    private async Task EnableFullAutoAsync() =>
        await ReadAsync<MeetingSettingsResponse>(await _client.PatchAsJsonAsync($"{Ws}/meeting-settings",
            new UpdateMeetingSettingsRequest(FullAutoEnabled: true), Json.Options, Ct));

    private Task<IssueDetail> IssueAsync(string key) => GetAsync<IssueDetail>(_client, $"{Ws}/issues/{key}");
}

/// <summary>With <see cref="MeetingAgentOptions.TitleProposals"/> turned off a meeting stores no rename (task 057 D8).</summary>
public sealed class MeetingRenameOffTests(PostgresFixture postgres)
    : ApiTestBase(postgres, new Dictionary<string, string?> { ["MeetingAgent:TitleProposals"] = "false" })
{
    [Fact]
    public async Task A_meeting_proposes_no_rename_while_the_switch_is_off()
    {
        var (client, workspace, _) = await NewWorkspaceAsync();
        var ws = $"/api/v1/workspaces/{workspace.Slug}";
        await ReadAsync<ProjectResponse>(await client.PostAsJsonAsync($"{ws}/projects", new CreateProjectRequest("KUP", "Kupro"), Json.Options, Ct),
            HttpStatusCode.Created);
        await ReadAsync<IssueDetail>(await client.PostAsJsonAsync($"{ws}/issues", new CreateIssueRequest("KUP", "Render delivery plan"), Json.Options, Ct),
            HttpStatusCode.Created);
        var meeting = await ReadAsync<MeetingResponse>(await client.PostAsJsonAsync($"{ws}/meetings",
            new StartMeetingRequest("KUP", MeetingType.Standup, null, "en"), Json.Options, Ct), HttpStatusCode.Created);

        var heard = await ReadAsync<TranscriptResult>(await client.PostAsJsonAsync($"{ws}/meetings/{meeting.Id}/transcript",
            new TranscriptRequest("Rename KUP-1 to Faster plan. KUP-1 is done."), Json.Options, Ct));

        heard.Proposals.ShouldHaveSingleItem().Operation.ShouldBe(ProposalOperation.State);
    }
}
