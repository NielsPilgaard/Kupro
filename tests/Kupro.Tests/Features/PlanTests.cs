using System.Net;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Plan;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Workspaces;
using Kupro.Tests.Infrastructure;

namespace Kupro.Tests.Features;

public sealed class PlanTests(PostgresFixture postgres) : ApiTestBase(postgres, clock: new StoppedClock())
{
    private static readonly DateOnly Jan = new(2027, 1, 1);
    private static readonly DateOnly Feb = new(2027, 2, 1);
    private HttpClient _client = null!;
    private WorkspaceSummary _workspace = null!;
    private string Ws => $"/api/v1/workspaces/{_workspace.Slug}";

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        (_client, _workspace, _) = await NewWorkspaceAsync();
        foreach (var key in new[] { "ATL", "BOR" })
        {
            await ReadAsync<ProjectResponse>(await _client.PostAsJsonAsync($"{Ws}/projects", new CreateProjectRequest(key, key), Json.Options, Ct),
                HttpStatusCode.Created);
        }
    }

    [Fact]
    public async Task Demand_is_spread_evenly_over_days_and_never_double_counted()
    {
        await CreateAsync(
            new("ATL", "Atlas 1.0", IssueType.Epic, Effort: 500, StartDate: Jan, DueDate: new DateOnly(2027, 2, 28)),
            new("ATL", "Search", IssueType.Feature, Parent: "#0", Effort: 59, StartDate: Jan, DueDate: new DateOnly(2027, 2, 28)));

        var plan = await PlanAsync("?from=2027-01-01&to=2027-02-01&project=ATL");

        var atlas = plan.Projects.ShouldHaveSingleItem();
        atlas.Cards.Single(c => c.Type == IssueType.Epic).CountedEffort.ShouldBe(0m); // its feature carries the estimate
        atlas.Months[0].DemandHours.ShouldBe(31m);                                   // 59 h over 59 days: 31 days in Jan
        atlas.Months[1].DemandHours.ShouldBe(28m);
        atlas.Health.CardsWithoutEffort.ShouldBe(0);
    }

    [Fact]
    public async Task Supply_follows_the_capacity_steps_and_the_gap_is_in_people()
    {
        await ReadAsync<List<CapacityEntry>>(await _client.PutAsJsonAsync($"{Ws}/projects/ATL/capacity",
            new SetCapacityRequest([new(new DateOnly(2027, 1, 15), 2), new(Feb, 3)]), Json.Options, Ct));
        await CreateAsync(new CreateIssueRequest("ATL", "Big feature", IssueType.Feature, Effort: 740, StartDate: Jan, DueDate: new DateOnly(2027, 1, 31)));

        var plan = await PlanAsync("?from=2027-01-01&to=2027-02-01&project=ATL");

        var (jan, feb) = (plan.Projects[0].Months[0], plan.Projects[0].Months[1]);
        jan.SupplyPeople.ShouldBe(2m);                  // 15 Jan normalises to the month
        jan.SupplyHours.ShouldBe(327.71m);              // 2 x 37 h x 31/7 weeks
        jan.DemandPeople.ShouldBe(4.52m);               // 740 h / 163.86 h per person
        jan.GapPeople.ShouldBe(2.52m);
        feb.SupplyPeople.ShouldBe(3m);
        plan.Totals[0].DemandHours.ShouldBe(740m);
    }

    [Fact]
    public async Task Flags_projects_without_dated_work_and_violated_dependencies()
    {
        var created = await CreateAsync(
            new("ATL", "API", IssueType.Feature, Effort: 10, StartDate: Jan, DueDate: new DateOnly(2027, 3, 31)),
            new("BOR", "Client", IssueType.Feature, StartDate: Feb, DueDate: new DateOnly(2027, 4, 30)));
        await _client.PostAsJsonAsync($"{Ws}/issues/{created[0].Key}/relations", new AddRelationRequest(RelationKind.Blocks, created[1].Key), Json.Options, Ct);
        await ReadAsync<ProjectResponse>(await _client.PostAsJsonAsync($"{Ws}/projects", new CreateProjectRequest("EMPTY", "Empty"), Json.Options, Ct),
            HttpStatusCode.Created);
        await ReadAsync<MilestoneResponse>(await _client.PostAsJsonAsync($"{Ws}/milestones", new CreateMilestoneRequest("Launch", new DateOnly(2027, 5, 1)), Json.Options, Ct),
            HttpStatusCode.Created);

        var plan = await PlanAsync("?from=2027-01-01&to=2027-12-01");

        plan.Projects.Single(p => p.Key == "EMPTY").Health.NoDatedWork.ShouldBeTrue();
        plan.Projects.Single(p => p.Key == "BOR").Health.CardsWithoutEffort.ShouldBe(1);
        plan.Dependencies.ShouldHaveSingleItem().Violated.ShouldBeTrue(); // API due 31 Mar, client starts 1 Feb
        plan.Milestones.ShouldHaveSingleItem().Name.ShouldBe("Launch");
    }

    [Fact]
    public async Task Budget_is_compared_with_the_whole_projects_estimates()
    {
        var created = await CreateAsync(
            new("ATL", "Atlas 1.0", IssueType.Epic, Effort: 500),
            new("ATL", "Search", IssueType.Feature, Parent: "#0", Effort: 60, StartDate: Jan, DueDate: Feb),
            new("ATL", "Dropped", IssueType.Feature, Effort: 40),
            new("ATL", "On its own", IssueType.Task, Effort: 8));
        await ReadAsync<IssueDetail>(await _client.PatchAsJsonAsync($"{Ws}/issues/{created[2].Key}", new UpdateIssueRequest(State: IssueState.Canceled), Json.Options, Ct));
        var today = DateOnly.FromDateTime(StoppedClock.Now.UtcDateTime);
        await SetBudgetAsync("atl", new(11_000, today.AddDays(-9), today.AddDays(10)));

        // A horizon long after the work: the budget isn't about the horizon.
        var plan = await PlanAsync("?from=2035-01-01&to=2035-02-01");

        var budget = plan.Projects.Single(p => p.Key == "ATL").Budget.ShouldNotBeNull();
        budget.Hours.ShouldBe(11_000m);
        budget.PlannedHours.ShouldBe(68m);  // the epic's feature carries its estimate, the canceled one is out, the loose task is in
        budget.PaceHours.ShouldNotBeNull().ShouldBe(5_500m, 550m); // day 10 of 20; the tolerance is one day, for a run across midnight
        budget.LoggedHours.ShouldBeNull();  // time registration is off
        plan.Projects.Single(p => p.Key == "BOR").Budget.ShouldBeNull();
    }

    [Fact]
    public async Task Budget_counts_as_if_canceled_issues_were_not_there()
    {
        var created = await CreateAsync(
            new("ATL", "Half its tasks dropped", IssueType.Feature),
            new("ATL", "Kept", IssueType.Task, Parent: "#0", Effort: 100),
            new("ATL", "Dropped", IssueType.Task, Parent: "#0", Effort: 30),
            new("ATL", "Estimated itself again", IssueType.Epic, Effort: 500),
            new("ATL", "Dropped feature", IssueType.Feature, Parent: "#3", Effort: 60));
        foreach (var dropped in new[] { created[2], created[4] })
        {
            await ReadAsync<IssueDetail>(await _client.PatchAsJsonAsync($"{Ws}/issues/{dropped.Key}", new UpdateIssueRequest(State: IssueState.Canceled), Json.Options, Ct));
        }

        await SetBudgetAsync("ATL", new(1_000));

        (await PlanAsync("?project=ATL")).Projects[0].Budget.ShouldNotBeNull().PlannedHours.ShouldBe(600m);
    }

    [Fact]
    public async Task Budget_is_optional_replaceable_and_removable()
    {
        (await GetAsync<ProjectResponse>(_client, $"{Ws}/projects/ATL")).Budget.ShouldBeNull();

        await SetBudgetAsync("ATL", new(11_000));
        (await GetAsync<ProjectResponse>(_client, $"{Ws}/projects/ATL")).Budget.ShouldBe(new ProjectBudget(11_000));
        (await PlanAsync("?project=ATL")).Projects[0].Budget.ShouldNotBeNull().PaceHours.ShouldBeNull();

        var fiveYears = new ProjectBudget(12_000.5m, Jan, new DateOnly(2031, 12, 31));
        await SetBudgetAsync("ATL", fiveYears);
        (await GetAsync<List<ProjectResponse>>(_client, $"{Ws}/projects")).Single(p => p.Key == "ATL").Budget.ShouldBe(fiveYears);

        (await _client.DeleteAsync($"{Ws}/projects/ATL/budget", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await GetAsync<ProjectResponse>(_client, $"{Ws}/projects/ATL")).Budget.ShouldBeNull();
        await ShouldBeProblemAsync(await _client.DeleteAsync($"{Ws}/projects/NONE/budget", Ct), HttpStatusCode.NotFound, "project_not_found");
    }

    [Fact]
    public async Task Budget_period_needs_both_days_in_order()
    {
        foreach (var budget in new ProjectBudget[] { new(100, Jan), new(100, null, Jan), new(100, Feb, Jan) })
        {
            await ShouldBeProblemAsync(await _client.PutAsJsonAsync($"{Ws}/projects/ATL/budget", budget, Json.Options, Ct), HttpStatusCode.BadRequest, "invalid_budget");
        }

        (await _client.PutAsJsonAsync($"{Ws}/projects/ATL/budget", new ProjectBudget(0), Json.Options, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Canceling_takes_hours_out_of_demand()
    {
        var end = new DateOnly(2027, 1, 31);
        var created = await CreateAsync(
            new("ATL", "Estimated", IssueType.Feature, Effort: 60, StartDate: Jan, DueDate: end),
            new("ATL", "Estimated by its tasks", IssueType.Feature, StartDate: Jan, DueDate: end),
            new("ATL", "Kept", Parent: "#1", Effort: 10),
            new("ATL", "Dropped", Parent: "#1", Effort: 30),
            new("BOR", "Another project's", Parent: "#1", Effort: 5));
        async Task<decimal> DemandAsync() => (await PlanAsync("?from=2027-01-01&to=2027-01-01&project=ATL")).Totals[0].DemandHours;
        (await DemandAsync()).ShouldBe(105m);

        await SetStateAsync(created[3].Key, IssueState.Canceled);
        (await DemandAsync()).ShouldBe(75m);

        await SetStateAsync(created[0].Key, IssueState.Canceled);
        (await DemandAsync()).ShouldBe(15m);
    }

    [Fact]
    public async Task Milestones_count_the_open_work_due_by_them()
    {
        var workshop = new DateOnly(2027, 1, 31);
        var created = await CreateAsync(
            new("ATL", "Dated feature", IssueType.Feature, Effort: 60, StartDate: Jan, DueDate: workshop),  // 0: covers its tasks
            new("ATL", "Covered task", Parent: "#0", Effort: 8, DueDate: workshop),
            new("ATL", "Late feature", IssueType.Feature, Effort: 100, StartDate: Jan, DueDate: Feb),       // 2: after the workshop
            new("ATL", "Its early task", Parent: "#2", Effort: 5, DueDate: Jan),
            new("ATL", "Overdue for years", Effort: 3, DueDate: new DateOnly(2020, 1, 1)),
            new("ATL", "Done", Effort: 7, DueDate: Jan),
            new("ATL", "Canceled", Effort: 7, DueDate: Jan),
            new("ATL", "Undated", Effort: 7),
            new("BOR", "Other project", Effort: 2, DueDate: workshop));
        await SetStateAsync(created[5].Key, IssueState.Done);
        await SetStateAsync(created[6].Key, IssueState.Canceled);
        await MilestoneAsync("Workshop", workshop);
        await MilestoneAsync("Atlas demo", workshop, "ATL");
        await MilestoneAsync("Launch", Feb);
        await MilestoneAsync("Bor kickoff", Jan, "BOR");

        var open = (await PlanAsync("?from=2027-01-01&to=2027-12-01")).Milestones.ToDictionary(m => m.Name, m => m.OpenDue);

        open["Workshop"].ShouldBe(new OpenWork(5, 70m));       // 60 (its task inside) + 5 + 3 + 2
        open["Atlas demo"].ShouldBe(new OpenWork(4, 68m));     // its own project only
        open["Launch"].ShouldBe(new OpenWork(6, 165m));        // the late feature now covers its early task
        open["Bor kickoff"].ShouldBe(new OpenWork(0, 0m));

        var atlas = await PlanAsync("?from=2027-01-01&to=2027-12-01&project=ATL");
        atlas.Milestones.Single(m => m.Name == "Workshop").OpenDue.Count.ShouldBe(4, "a workspace milestone counts the plan's projects");
        atlas.Milestones.ShouldNotContain(m => m.Name == "Bor kickoff");

        // The search the marker opens finds the same issues.
        var found = await GetAsync<IssuePage>(_client, $"{Ws}/issues?q={Uri.EscapeDataString("due:<=2027-01-31 state:backlog,todo,inProgress,inReview")}");
        found.Items.Count.ShouldBe(5);

        await SetStateAsync(created[4].Key, IssueState.Done);
        (await PlanAsync("?from=2027-01-01&to=2027-12-01")).Milestones.Single(m => m.Name == "Workshop").OpenDue.ShouldBe(new OpenWork(4, 67m));
    }

    [Fact]
    public async Task Milestone_hours_count_an_epic_only_when_its_features_have_no_estimates()
    {
        await CreateAsync(
            new("ATL", "Estimated by its features", IssueType.Epic, Effort: 500, StartDate: Jan, DueDate: Feb),
            new("ATL", "Feature without its own estimate", IssueType.Feature, Parent: "#0", StartDate: Jan, DueDate: Feb),
            new("ATL", "Task", Parent: "#1", Effort: 6, DueDate: Feb),
            new("ATL", "Estimated itself", IssueType.Epic, Effort: 40, StartDate: Jan, DueDate: Feb));
        await MilestoneAsync("Launch", Feb);

        var plan = await PlanAsync("?from=2027-01-01&to=2027-12-01");

        plan.Milestones.ShouldHaveSingleItem().OpenDue.ShouldBe(new OpenWork(4, 46m));
    }

    [Fact]
    public async Task Features_flag_open_tasks_due_by_the_nearest_milestone_and_partly_dated_tasks()
    {
        var created = await CreateAsync(
            new("ATL", "Both", IssueType.Feature),
            new("ATL", "In January", Parent: "#0", DueDate: Jan.AddDays(9)),
            new("ATL", "On the day", Parent: "#0", DueDate: Jan.AddDays(30)),
            new("ATL", "No date", Parent: "#0"),
            new("ATL", "Only later work", IssueType.Feature),
            new("ATL", "In March", Parent: "#4", DueDate: new DateOnly(2027, 3, 1)),
            new("ATL", "After the last milestone", IssueType.Feature),
            new("ATL", "In June", Parent: "#6", DueDate: new DateOnly(2027, 6, 1)),
            new("ATL", "Undated only", IssueType.Feature),
            new("ATL", "No date either", Parent: "#8"));
        await MilestoneAsync("Launch", new DateOnly(2027, 4, 1));
        await MilestoneAsync("Workshop", Jan.AddDays(30));
        await MilestoneAsync("Not ours", Jan.AddDays(14), "BOR");

        var atlas = (await PlanAsync("?from=2027-01-01&to=2027-12-01")).Projects.Single(p => p.Key == "ATL");
        PlanCard Card(int i) => atlas.Cards.Single(c => c.Key == created[i].Key);

        Card(0).OpenBy.ShouldBe(new OpenByMilestone("Workshop", Jan.AddDays(30), 2));
        Card(0).SomeTasksUndated.ShouldBeTrue();
        Card(4).OpenBy.ShouldBe(new OpenByMilestone("Launch", new DateOnly(2027, 4, 1), 1));
        Card(4).SomeTasksUndated.ShouldBeFalse();
        Card(6).OpenBy.ShouldBeNull();
        Card(8).SomeTasksUndated.ShouldBeFalse();
        atlas.Health.FeaturesOpenByMilestone.ShouldBe(2);
        atlas.Health.FeaturesPartlyDated.ShouldBe(1);

        // The undated task is done, and so is the work for the workshop: both flags go.
        foreach (var i in new[] { 1, 2, 3 })
        {
            await SetStateAsync(created[i].Key, i == 3 ? IssueState.Canceled : IssueState.Done);
        }

        atlas = (await PlanAsync("?from=2027-01-01&to=2027-12-01")).Projects.Single(p => p.Key == "ATL");
        Card(0).OpenBy.ShouldBeNull();
        Card(0).SomeTasksUndated.ShouldBeFalse();
    }

    [Fact]
    public async Task A_canceled_feature_carries_no_flags()
    {
        var created = await CreateAsync(
            new("ATL", "Dropped", IssueType.Feature),
            new("ATL", "Left open", Parent: "#0", DueDate: Jan),
            new("ATL", "Left open, no date", Parent: "#0"));
        await MilestoneAsync("Workshop", Jan.AddDays(30));
        await SetStateAsync(created[0].Key, IssueState.Canceled);

        var atlas = (await PlanAsync("?from=2027-01-01&to=2027-12-01")).Projects.Single(p => p.Key == "ATL");

        var card = atlas.Cards.ShouldHaveSingleItem();
        (card.OpenBy, card.SomeTasksUndated).ShouldBe((null, false));
        (atlas.Health.FeaturesOpenByMilestone, atlas.Health.FeaturesPartlyDated).ShouldBe((0, 0));
    }

    [Fact]
    public async Task Features_count_their_overdue_tasks()
    {
        var today = DateOnly.FromDateTime(StoppedClock.Now.UtcDateTime);
        var created = await CreateAsync(
            new("ATL", "Late", IssueType.Feature),
            new("ATL", "Yesterday", Parent: "#0", DueDate: today.AddDays(-1)),
            new("ATL", "Long ago, done", Parent: "#0", DueDate: today.AddDays(-90)),
            new("ATL", "Today", Parent: "#0", DueDate: today),
            new("ATL", "On time", IssueType.Feature),
            new("ATL", "Next month", Parent: "#4", DueDate: today.AddDays(30)),
            new("ATL", "Dropped", IssueType.Feature),
            new("ATL", "Its late task", Parent: "#6", DueDate: today.AddDays(-1)));
        await SetStateAsync(created[2].Key, IssueState.Done);
        await SetStateAsync(created[6].Key, IssueState.Canceled);

        var atlas = (await PlanAsync("?project=ATL")).Projects.ShouldHaveSingleItem();

        atlas.Cards.ToDictionary(c => c.Title, c => c.OverdueTasks)
            .ShouldBe(new Dictionary<string, int> { ["Late"] = 1, ["On time"] = 0, ["Dropped"] = 0 }, ignoreOrder: true);
        atlas.Health.FeaturesOverdue.ShouldBe(1);
    }

    [Fact]
    public async Task Horizon_must_run_forward()
    {
        await ShouldBeProblemAsync(await _client.GetAsync($"{Ws}/plan?from=2027-05-01&to=2027-01-01", Ct), HttpStatusCode.BadRequest, "invalid_horizon");
    }

    private async Task<List<IssueSummary>> CreateAsync(params CreateIssueRequest[] issues) =>
        await ReadAsync<List<IssueSummary>>(await _client.PostAsJsonAsync($"{Ws}/issues/bulk", new CreateIssuesRequest(issues), Json.Options, Ct),
            HttpStatusCode.Created);

    private async Task SetStateAsync(string key, IssueState state) =>
        await ReadAsync<IssueDetail>(await _client.PatchAsJsonAsync($"{Ws}/issues/{key}", new UpdateIssueRequest(State: state), Json.Options, Ct));

    private async Task MilestoneAsync(string name, DateOnly date, string? project = null) =>
        await ReadAsync<MilestoneResponse>(await _client.PostAsJsonAsync($"{Ws}/milestones", new CreateMilestoneRequest(name, date, project), Json.Options, Ct),
            HttpStatusCode.Created);

    private async Task SetBudgetAsync(string project, ProjectBudget budget) =>
        (await ReadAsync<ProjectBudget>(await _client.PutAsJsonAsync($"{Ws}/projects/{project}/budget", budget, Json.Options, Ct))).ShouldBe(budget);

    private Task<PlanResponse> PlanAsync(string query) => GetAsync<PlanResponse>(_client, $"{Ws}/plan{query}");

    /// <summary>Stands still, so a run across midnight has one today.</summary>
    private sealed class StoppedClock : TimeProvider
    {
        public static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
