using System.Net;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Sprints;
using Kupro.Api.Features.Workspaces;
using Kupro.Tests.Infrastructure;

namespace Kupro.Tests.Features;

public sealed class SprintTests(PostgresFixture postgres) : ApiTestBase(postgres)
{
    private HttpClient _client = null!;
    private WorkspaceSummary _workspace = null!;
    private string Ws => $"/api/v1/workspaces/{_workspace.Slug}";

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        (_client, _workspace, _) = await NewWorkspaceAsync();
        await ReadAsync<ProjectResponse>(await _client.PostAsJsonAsync($"{Ws}/projects", new CreateProjectRequest("SPR", "Sprinting"), Json.Options, Ct),
            HttpStatusCode.Created);
    }

    [Fact]
    public async Task Full_cycle_plan_start_fill_close_moves_unfinished_to_next_sprint()
    {
        var one = await CreateSprintAsync("Sprint 1", 0);
        var two = await CreateSprintAsync("Sprint 2", 14);
        await ReadAsync<SprintResponse>(await _client.PostAsync($"{Ws}/sprints/{one.Id}/start", null, Ct));

        var done = await CreateIssueAsync(new("SPR", "Done work", State: IssueState.Done, Effort: 5, Sprint: "active"));
        var open = await CreateIssueAsync(new("SPR", "Open work", State: IssueState.InProgress, Effort: 3, Sprint: "active"));
        await CreateIssueAsync(new("SPR", "Not in a sprint"));

        var active = await GetAsync<IssuePage>(_client, $"{Ws}/issues?sprint=active");
        active.Items.Select(i => i.Key).Order().ShouldBe(new[] { done.Key, open.Key }.Order());
        var running = await GetAsync<SprintResponse>(_client, $"{Ws}/sprints/{one.Id}");
        running.Effort.ShouldBe(8m);
        running.DoneEffort.ShouldBe(5m);

        var closed = await ReadAsync<CloseSprintResponse>(await _client.PostAsJsonAsync($"{Ws}/sprints/{one.Id}/close",
            new CloseSprintRequest(UnfinishedDestination.Next), Json.Options, Ct));

        closed.Moved.ShouldBe(1);
        closed.MovedTo!.Id.ShouldBe(two.Id);
        closed.Sprint.State.ShouldBe(SprintState.Closed);
        (await GetAsync<IssueDetail>(_client, $"{Ws}/issues/{open.Key}")).Id.ShouldBe(open.Id);
        (await GetAsync<IssuePage>(_client, $"{Ws}/issues?sprint={two.Id}")).Items.ShouldHaveSingleItem().Key.ShouldBe(open.Key);
        (await GetAsync<IssuePage>(_client, $"{Ws}/issues?sprint={one.Id}")).Items.ShouldHaveSingleItem().Key.ShouldBe(done.Key);
    }

    [Fact]
    public async Task Canceled_work_is_in_neither_the_sprints_total_nor_its_report()
    {
        var sprint = await CreateSprintAsync("Sprint 1", 0);
        await _client.PostAsync($"{Ws}/sprints/{sprint.Id}/start", null, Ct);
        await CreateIssueAsync(new("SPR", "Done work", State: IssueState.Done, Effort: 40, Sprint: "active"));
        var dropped = await CreateIssueAsync(new("SPR", "Dropped", Effort: 10, Sprint: "active"));
        await ReadAsync<IssueDetail>(await _client.PatchAsJsonAsync($"{Ws}/issues/{dropped.Key}", new UpdateIssueRequest(State: IssueState.Canceled), Json.Options, Ct));

        var listed = (await GetAsync<List<SprintResponse>>(_client, $"{Ws}/sprints")).ShouldHaveSingleItem();
        (listed.DoneEffort, listed.Effort, listed.IssueCount).ShouldBe((40m, 40m, 2));

        var report = await GetAsync<SprintReview>(_client, $"{Ws}/sprints/{sprint.Id}/review");
        report.Sprint.Effort.ShouldBe(40m);
        (report.Summary.Completed, report.Summary.Remaining, report.Summary.CompletionPercent).ShouldBe((40m, 0m, 100));
    }

    [Fact]
    public async Task Only_one_sprint_per_project_is_active()
    {
        var one = await CreateSprintAsync("A", 0);
        var two = await CreateSprintAsync("B", 14);
        await _client.PostAsync($"{Ws}/sprints/{one.Id}/start", null, Ct);

        await ShouldBeProblemAsync(await _client.PostAsync($"{Ws}/sprints/{two.Id}/start", null, Ct),
            HttpStatusCode.Conflict, "sprint_already_active");
    }

    [Fact]
    public async Task Closing_without_a_next_sprint_needs_the_backlog_option()
    {
        var only = await CreateSprintAsync("Last", 0);
        await _client.PostAsync($"{Ws}/sprints/{only.Id}/start", null, Ct);
        var open = await CreateIssueAsync(new("SPR", "Leftover", Sprint: only.Id.ToString()));

        await ShouldBeProblemAsync(await _client.PostAsJsonAsync($"{Ws}/sprints/{only.Id}/close",
            new CloseSprintRequest(UnfinishedDestination.Next), Json.Options, Ct), HttpStatusCode.Conflict, "no_next_sprint");

        var closed = await ReadAsync<CloseSprintResponse>(await _client.PostAsJsonAsync($"{Ws}/sprints/{only.Id}/close",
            new CloseSprintRequest(UnfinishedDestination.Backlog), Json.Options, Ct));
        closed.MovedTo.ShouldBeNull();
        (await GetAsync<IssuePage>(_client, $"{Ws}/issues?sprint=none")).Items.ShouldContain(i => i.Key == open.Key);
    }

    [Fact]
    public async Task Issues_cannot_join_closed_sprints_or_other_projects_sprints()
    {
        await ReadAsync<ProjectResponse>(await _client.PostAsJsonAsync($"{Ws}/projects", new CreateProjectRequest("OTH", "Other"), Json.Options, Ct),
            HttpStatusCode.Created);
        var other = await ReadAsync<SprintResponse>(await _client.PostAsJsonAsync($"{Ws}/sprints",
            new CreateSprintRequest("OTH", "Theirs", new DateOnly(2027, 1, 4), new DateOnly(2027, 1, 15)), Json.Options, Ct), HttpStatusCode.Created);

        await ShouldBeProblemAsync(await _client.PostAsJsonAsync($"{Ws}/issues", new CreateIssueRequest("SPR", "Wrong sprint", Sprint: other.Id.ToString()), Json.Options, Ct),
            HttpStatusCode.BadRequest, "invalid_sprint");
        await ShouldBeProblemAsync(await _client.PostAsJsonAsync($"{Ws}/issues", new CreateIssueRequest("SPR", "No active", Sprint: "active"), Json.Options, Ct),
            HttpStatusCode.BadRequest, "invalid_sprint");
    }

    [Fact]
    public async Task Only_a_planned_empty_sprint_can_be_deleted_and_only_in_its_own_workspace_by_a_member()
    {
        var active = await CreateSprintAsync("Running", 0);
        await _client.PostAsync($"{Ws}/sprints/{active.Id}/start", null, Ct);
        var filled = await CreateSprintAsync("Filled", 14);
        await CreateIssueAsync(new("SPR", "Planned work", Sprint: filled.Id.ToString()));
        var empty = await CreateSprintAsync("Oops", 28);
        var (stranger, theirs, _) = await NewWorkspaceAsync("Other");
        var gus = TestUser.New("Gus");
        var invite = await ReadAsync<MemberResponse>(await _client.PostAsJsonAsync($"{Ws}/members",
            new InviteMemberRequest(gus.Email, WorkspaceRole.Guest), Json.Options, Ct), HttpStatusCode.Created);
        var guest = Factory.CreateUserClient(gus);
        (await guest.PostAsync($"/api/v1/invites/{invite.Id}/accept", null, Ct)).EnsureSuccessStatusCode();

        await ShouldBeProblemAsync(await _client.DeleteAsync($"{Ws}/sprints/{active.Id}", Ct), HttpStatusCode.Conflict, "sprint_not_planned");
        await ShouldBeProblemAsync(await _client.DeleteAsync($"{Ws}/sprints/{filled.Id}", Ct), HttpStatusCode.Conflict, "sprint_not_empty");
        await ShouldBeProblemAsync(await stranger.DeleteAsync($"/api/v1/workspaces/{theirs.Slug}/sprints/{empty.Id}", Ct),
            HttpStatusCode.NotFound, "sprint_not_found");
        await ShouldBeProblemAsync(await guest.DeleteAsync($"{Ws}/sprints/{empty.Id}", Ct), HttpStatusCode.Forbidden, "insufficient_role");
        (await GetAsync<List<SprintResponse>>(_client, $"{Ws}/sprints")).Count.ShouldBe(3, "nothing was deleted yet");

        (await _client.DeleteAsync($"{Ws}/sprints/{empty.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await GetAsync<List<SprintResponse>>(_client, $"{Ws}/sprints")).Select(s => s.Name).ShouldBe(["Running", "Filled"]);
        await ShouldBeProblemAsync(await _client.DeleteAsync($"{Ws}/sprints/{empty.Id}", Ct), HttpStatusCode.NotFound, "sprint_not_found");
    }

    private async Task<SprintResponse> CreateSprintAsync(string name, int offsetDays)
    {
        var start = new DateOnly(2027, 1, 4).AddDays(offsetDays);
        return await ReadAsync<SprintResponse>(await _client.PostAsJsonAsync($"{Ws}/sprints",
            new CreateSprintRequest("SPR", name, start, start.AddDays(11)), Json.Options, Ct), HttpStatusCode.Created);
    }

    private async Task<IssueDetail> CreateIssueAsync(CreateIssueRequest request) =>
        await ReadAsync<IssueDetail>(await _client.PostAsJsonAsync($"{Ws}/issues", request, Json.Options, Ct), HttpStatusCode.Created);
}
