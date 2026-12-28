using System.Text.Json;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Plan;
using Kupro.Api.Features.Projects;
using Kupro.Tests.Infrastructure;

namespace Kupro.Tests.Features;

/// <summary>The plan's arithmetic without a database. <see cref="PlanTests"/> covers the queries and the API.</summary>
public sealed class PlanCalculationTests
{
    private static readonly DateOnly Jan = new(2027, 1, 1);
    private static readonly DateOnly JanEnd = new(2027, 1, 31);
    private static readonly ProjectRow Atlas = new(Guid.NewGuid(), "ATL", "Atlas", ProjectColor.Verdigris, BudgetHours: 1_000);

    public static TheoryData<IssueState> States => [.. Enum.GetValues<IssueState>()];

    [Theory]
    [MemberData(nameof(States))]
    public void The_rules_for_queries_agree_with_the_rules_for_code(IssueState state)
    {
        var issue = new Issue { Key = "ATL-1", Title = "Issue", State = state };
        IssueRules.Open.Compile()(issue).ShouldBe(!IssueRules.IsClosed(state));
        IssueRules.Counting.Compile()(issue).ShouldBe(IssueRules.Counts(state));
    }

    public static TheoryData<string> RollUpNames => [.. RollUps().Select(r => r.Why)];

    private static List<(string Why, CardRow[] Cards, WorkRow[] Work, decimal Hours)> RollUps()
    {
        var epic = Card("E", IssueType.Epic, effort: 500);
        var plainEpic = Card("P", IssueType.Epic);
        var feature = Card("F", IssueType.Feature, epic, effort: 60);
        var plain = Card("F", IssueType.Feature, epic);
        return
        [
            ("an estimated feature covers its epic", [epic, feature], [], 60),
            ("an epic without estimated features counts its own", [epic, plain], [], 500),
            ("a feature's estimate covers its tasks", [feature], [Task(8, feature)], 60),
            ("a feature without one counts its tasks, and they cover the epic", [epic, plain], [Task(8, plain), Task(5, plain, IssueState.Done)], 13),
            ("an epic without an estimate counts its tasks", [plainEpic], [Task(7, plainEpic)], 7),
            ("a canceled feature is out, its open tasks too", [Canceled(feature)], [Task(8, feature)], 0),
            ("a canceled feature doesn't cover its epic", [epic, Canceled(feature)], [], 500),
            ("a canceled task is out", [plain], [Task(8, plain), Task(30, plain, IssueState.Canceled)], 8),
            ("canceled tasks alone don't cover the epic", [epic, plain], [Task(30, plain, IssueState.Canceled)], 500),
            ("a canceled epic leaves its live features in", [Canceled(epic), feature], [], 60),
            ("done work still counts", [feature with { State = IssueState.Done }], [], 60),
        ];
    }

    [Theory]
    [MemberData(nameof(RollUpNames))]
    public void Demand_and_budget_count_the_same_hours(string why)
    {
        var (_, cards, work, hours) = RollUps().Single(r => r.Why == why);

        var project = Calculate(cards, work).Projects.ShouldHaveSingleItem();

        project.Cards.Sum(c => c.CountedEffort).ShouldBe(hours, why);
        project.Months.ShouldHaveSingleItem().DemandHours.ShouldBe(hours, why);
        project.Budget.ShouldNotBeNull().PlannedHours.ShouldBe(hours, why);
    }

    [Fact]
    public void Loose_tasks_are_in_the_budget_only_and_canceled_ones_nowhere()
    {
        var project = Calculate([], [Task(8), Task(5, state: IssueState.Done), Task(30, state: IssueState.Canceled)]).Projects[0];

        project.Budget.ShouldNotBeNull().PlannedHours.ShouldBe(13m);
        project.Months[0].DemandHours.ShouldBe(0m);
    }

    [Fact]
    public void A_canceled_card_is_no_gap_in_the_plan()
    {
        var dropped = Canceled(Card("F", IssueType.Feature));

        var health = Calculate([dropped, Canceled(Card("G", IssueType.Feature)) with { StartDate = null }], [Task(3, dropped)]).Projects[0].Health;

        health.ShouldBe(new PlanHealth(NoDatedWork: true, 0, 0, 0, 0, 0));
        Calculate([Card("F", IssueType.Feature) with { StartDate = null }]).Projects[0].Health.ShouldBe(new PlanHealth(true, 1, 1, 0, 0, 0));
    }

    [Fact]
    public void A_milestone_leaves_out_closed_work_and_counts_no_hour_twice()
    {
        var epic = Card("E", IssueType.Epic, effort: 500);
        var feature = Card("F", IssueType.Feature, epic, effort: 60);
        var done = Card("D", IssueType.Feature, effort: 40) with { State = IssueState.Done };

        var plan = Calculate([epic, feature, done, Canceled(Card("C", IssueType.Feature, effort: 9))],
            [Task(8, feature), Task(3), Task(4, state: IssueState.Done), Task(5, state: IssueState.Canceled)], [new(Guid.NewGuid(), "Launch", JanEnd, null)]);

        plan.Milestones.ShouldHaveSingleItem().OpenDue.ShouldBe(new OpenWork(4, 63m)); // the epic and the task under the feature add no hours
    }

    [Fact]
    public void A_task_in_a_project_outside_the_plan_counts_on_its_card_but_not_by_the_milestone()
    {
        var feature = Card("F", IssueType.Feature);

        var plan = Calculate([feature], [Task(8, feature) with { ProjectId = Guid.NewGuid() }], [new(Guid.NewGuid(), "Launch", JanEnd, null)]);

        var card = plan.Projects[0].Cards.ShouldHaveSingleItem();
        (card.CountedEffort, card.Total, card.OpenBy?.Tasks).ShouldBe((8m, 1, 1));
        plan.Milestones[0].OpenDue.ShouldBe(new OpenWork(1, 0m)); // the feature
    }

    public sealed record DemandCase(string Name, decimal HoursPerWeek, DateOnly From, DateOnly To, DemandProject[] Projects, PlanMonth[] Totals)
    {
        public override string ToString() => Name;
    }

    public sealed record DemandCard(decimal CountedEffort, DateOnly? StartDate, DateOnly? DueDate);

    public sealed record DemandProject(DemandCard[] Cards, CapacityEntry[] Capacity, PlanMonth[] Months);

    public static TheoryData<DemandCase> DemandCases =>
        [.. JsonSerializer.Deserialize<DemandCase[]>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "demand.cases.json")), Json.Options)!];

    /// <summary>The cases demand.test.ts runs too: the band a person drags must agree with the API.</summary>
    [Theory]
    [MemberData(nameof(DemandCases))]
    public void Months_match_the_cases_shared_with_the_web(DemandCase c)
    {
        var projects = c.Projects.Select((_, i) => new ProjectRow(Guid.NewGuid(), $"P{i}", $"P{i}", ProjectColor.Verdigris)).ToList();
        var plan = PlanCalculation.Calculate(new PlanRows(c.From, c.To, c.HoursPerWeek, projects,
            c.Projects.SelectMany((p, i) => p.Cards.Select((card, n) => new CardRow(Guid.NewGuid(), $"P{i}-{n}", "Card", IssueType.Feature, IssueState.Todo,
                projects[i].Id, null, card.StartDate, card.DueDate, card.CountedEffort))).ToList(),
            [], c.Projects.SelectMany((p, i) => p.Capacity.Select(e => new CapacityRow(projects[i].Id, e.FromMonth, e.People))).ToList(), [], []), Jan);

        for (var i = 0; i < projects.Count; i++)
        {
            plan.Projects[i].Months.ShouldBe(c.Projects[i].Months, c.Name);
        }

        plan.Totals.ShouldBe(c.Totals, c.Name);
    }

    [Fact]
    public void Even_pace_stays_inside_the_budget()
    {
        var to = new DateOnly(2027, 1, 10);
        PlanCalculation.PaceHours(100, Jan, to, Jan.AddDays(-1)).ShouldBe(0m);
        PlanCalculation.PaceHours(100, Jan, to, Jan).ShouldBe(10m);
        PlanCalculation.PaceHours(100, Jan, to, to.AddDays(30)).ShouldBe(100m);
    }

    private static PlanResponse Calculate(CardRow[] cards, WorkRow[]? work = null, MilestoneResponse[]? milestones = null) =>
        PlanCalculation.Calculate(new PlanRows(Jan, Jan, 37, [Atlas], cards, work ?? [], [], milestones ?? [], []), Jan);

    private static CardRow Card(string key, IssueType type, CardRow? parent = null, decimal? effort = null) =>
        new(Guid.NewGuid(), key, key, type, IssueState.Todo, Atlas.Id, parent?.Id, Jan, JanEnd, effort);

    private static CardRow Canceled(CardRow card) => card with { State = IssueState.Canceled };

    private static WorkRow Task(decimal effort, CardRow? parent = null, IssueState state = IssueState.Todo) =>
        new(Atlas.Id, parent?.Id, IssueType.Task, state, JanEnd, 1, effort);
}
