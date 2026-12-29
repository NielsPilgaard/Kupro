using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Projects;

namespace Kupro.Api.Features.Plan;

/// <param name="From">First day of the first month.</param>
/// <param name="To">First day of the last month.</param>
/// <param name="Work">Tasks in the projects and every child of a card, added up.</param>
/// <param name="Capacity">In date order.</param>
/// <param name="Milestones">In date order.</param>
/// <param name="Blocks">Dependencies between the cards.</param>
internal sealed record PlanRows(
    DateOnly From,
    DateOnly To,
    decimal HoursPerWeek,
    IReadOnlyList<ProjectRow> Projects,
    IReadOnlyList<CardRow> Cards,
    IReadOnlyList<WorkRow> Work,
    IReadOnlyList<CapacityRow> Capacity,
    IReadOnlyList<MilestoneResponse> Milestones,
    IReadOnlyList<BlockRow> Blocks);

internal sealed record ProjectRow(
    Guid Id, string Key, string Name, ProjectColor Color, decimal? BudgetHours = null, DateOnly? BudgetFrom = null, DateOnly? BudgetTo = null);

/// <summary>An epic or a feature.</summary>
internal sealed record CardRow(
    Guid Id, string Key, string Title, IssueType Type, IssueState State, Guid ProjectId, Guid? ParentId, DateOnly? StartDate, DateOnly? DueDate, decimal? Effort);

/// <summary>Issues alike in everything but their hours. A child can be in another project than its parent.</summary>
internal sealed record WorkRow(Guid ProjectId, Guid? ParentId, IssueType Type, IssueState State, DateOnly? DueDate, int Count, decimal Effort);

internal sealed record CapacityRow(Guid ProjectId, DateOnly FromMonth, decimal People);

internal sealed record BlockRow(Guid BlockerId, Guid BlockedId);

/// <summary>The plan's arithmetic: rows and today's date in, the plan out. Which work counts is <see cref="IssueRules"/>' decision.</summary>
internal static class PlanCalculation
{
    public static PlanResponse Calculate(PlanRows rows, DateOnly today)
    {
        var horizonEnd = rows.To.AddMonths(1).AddDays(-1);
        var months = Months(rows.From, rows.To).ToList();
        var projectKeyOf = rows.Projects.ToDictionary(p => p.Id, p => p.Key);
        var keyOf = rows.Cards.ToDictionary(c => c.Id, c => c.Key);
        var childrenOf = rows.Work.Where(w => w.ParentId is not null).ToLookup(w => w.ParentId!.Value);
        var (hoursOf, coveredEpics) = RollUp(rows.Cards, childrenOf);

        PlanCard Card(CardRow c)
        {
            var children = childrenOf[c.Id];
            // A canceled feature is out of the plan, whatever its tasks say.
            var open = c.Type == IssueType.Feature && IssueRules.Counts(c.State)
                ? children.Where(w => w.Type == IssueType.Task && !IssueRules.IsClosed(w.State)).ToList() : [];
            // Milestones are in date order, so the first with open tasks is the nearest.
            var openBy = open.Count == 0 ? null : rows.Milestones.Where(m => AppliesTo(m, projectKeyOf[c.ProjectId]))
                .Select(m => new OpenByMilestone(m.Name, m.Date, open.Where(t => t.DueDate <= m.Date).Sum(t => t.Count)))
                .FirstOrDefault(m => m.Tasks > 0);
            return new PlanCard(c.Key, c.Title, c.Type, c.State, projectKeyOf[c.ProjectId],
                c.ParentId is { } p ? keyOf.GetValueOrDefault(p) : null,
                c.StartDate, c.DueDate, c.Effort, hoursOf.GetValueOrDefault(c.Id),
                children.Where(w => w.State == IssueState.Done).Sum(w => w.Count), children.Sum(w => w.Count),
                openBy, open.Any(t => t.DueDate is null) && open.Any(t => t.DueDate is not null),
                open.Where(t => t.DueDate < today).Sum(t => t.Count));
        }

        var cardsOf = rows.Cards.ToLookup(c => c.ProjectId, Card);
        var covered = rows.Cards.Where(c => coveredEpics.Contains(c.Id)).Select(c => c.Key).ToHashSet();
        var capacityOf = rows.Capacity.ToLookup(c => c.ProjectId, c => new CapacityEntry(c.FromMonth, c.People));
        // Tasks on their own aren't cards, but their hours come out of the budget too.
        var looseHours = rows.Work.Where(w => w.Type == IssueType.Task && w.ParentId is null && IssueRules.Counts(w.State))
            .GroupBy(w => w.ProjectId).ToDictionary(g => g.Key, g => g.Sum(w => w.Effort));

        var projects = rows.Projects.Select(p =>
        {
            var cards = cardsOf[p.Id].OrderBy(c => c.StartDate ?? DateOnly.MaxValue).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
            var capacity = capacityOf[p.Id].ToList();
            var budget = p.BudgetHours is not { } hours ? null : new PlanBudget(hours, p.BudgetFrom, p.BudgetTo,
                Round(looseHours.GetValueOrDefault(p.Id) + cards.Sum(c => c.CountedEffort)), PaceHours(hours, p.BudgetFrom, p.BudgetTo, today));
            return new PlanProject(p.Key, p.Name, p.Color, capacity,
                months.Select(m => Month(m, cards, capacity, rows.HoursPerWeek)).ToList(), cards, Health(cards, covered, rows.From, horizonEnd), budget);
        }).ToList();

        var cardByKey = projects.SelectMany(p => p.Cards).ToDictionary(c => c.Key);
        var dependencies = rows.Blocks.Select(b =>
        {
            var (blocker, blocked) = (cardByKey[keyOf[b.BlockerId]], cardByKey[keyOf[b.BlockedId]]);
            return new PlanDependency(blocker.Key, blocked.Key, blocker.DueDate > blocked.StartDate);
        }).ToList();

        var openCards = rows.Cards.Where(c => !IssueRules.IsClosed(c.State) && c.DueDate is not null).ToList();
        // Listed projects only: a card can have tasks in one that isn't.
        var openTasks = rows.Work.Where(w => w.Type == IssueType.Task && !IssueRules.IsClosed(w.State) && w.DueDate is not null && projectKeyOf.ContainsKey(w.ProjectId)).ToList();
        var milestones = rows.Milestones.Select(m =>
        {
            var cards = openCards.Where(c => c.DueDate <= m.Date && AppliesTo(m, projectKeyOf[c.ProjectId])).ToList();
            // An epic with estimated features has no hours of its own, and a card's estimate covers its tasks.
            var estimated = cards.Where(c => c.Effort > 0 && !coveredEpics.Contains(c.Id)).ToDictionary(c => c.Id, c => c.Effort!.Value);
            var tasks = openTasks.Where(t => t.DueDate <= m.Date && AppliesTo(m, projectKeyOf[t.ProjectId])).ToList();
            var taskHours = tasks.Where(t => t.ParentId is not { } parent || !estimated.ContainsKey(parent)).Sum(t => t.Effort);
            return new PlanMilestone(m.Id, m.Name, m.Date, m.ProjectKey,
                new OpenWork(cards.Count + tasks.Sum(t => t.Count), Round(estimated.Values.Sum() + taskHours)));
        }).ToList();

        return new PlanResponse(rows.From, rows.To, rows.HoursPerWeek, projects, Totals(months, projects, rows.HoursPerWeek), milestones,
            dependencies, dependencies.Count(d => d.Violated));
    }

    /// <summary>
    /// The hours each card adds, for demand and budget alike: its own estimate, else its tasks'. An epic adds none when a
    /// feature of it has hours; those epics are returned as covered. Work that doesn't count is as if it weren't there.
    /// </summary>
    private static (Dictionary<Guid, decimal> Hours, HashSet<Guid> CoveredEpics) RollUp(IReadOnlyList<CardRow> cards, ILookup<Guid, WorkRow> childrenOf)
    {
        var counting = cards.Where(c => IssueRules.Counts(c.State)).ToList();
        var hours = counting.ToDictionary(c => c.Id, c =>
            c.Effort ?? childrenOf[c.Id].Where(w => w.Type == IssueType.Task && IssueRules.Counts(w.State)).Sum(w => w.Effort));
        var covered = counting.Where(c => c.Type == IssueType.Feature && c.ParentId is not null && hours[c.Id] > 0)
            .Select(c => c.ParentId!.Value).ToHashSet();
        foreach (var epic in covered.Where(hours.ContainsKey))
        {
            hours[epic] = 0;
        }

        return (hours, covered);
    }

    private static PlanHealth Health(IReadOnlyList<PlanCard> all, HashSet<string> coveredEpics, DateOnly start, DateOnly end)
    {
        var cards = all.Where(c => IssueRules.Counts(c.State)).ToList();
        return new PlanHealth(
            NoDatedWork: !cards.Any(c => c.StartDate <= end && c.DueDate >= start),
            CardsWithoutEffort: cards.Count(c => c.CountedEffort == 0 && !coveredEpics.Contains(c.Key)),
            CardsWithoutDates: cards.Count(c => c.StartDate is null || c.DueDate is null),
            FeaturesOpenByMilestone: cards.Count(c => c.OpenBy is not null),
            FeaturesPartlyDated: cards.Count(c => c.SomeTasksUndated),
            FeaturesOverdue: cards.Count(c => c.OverdueTasks > 0));
    }

    /// <summary>Demand and supply for one month of one project. Mirrored in web/src/features/plan/demand.ts; both read demand.cases.json.</summary>
    internal static PlanMonth Month(DateOnly month, IReadOnlyList<PlanCard> cards, IReadOnlyList<CapacityEntry> steps, decimal hoursPerWeek)
    {
        var monthEnd = month.AddMonths(1).AddDays(-1);
        decimal demand = 0;
        foreach (var card in cards)
        {
            if (card.CountedEffort <= 0 || card.StartDate is not { } s || card.DueDate is not { } d || d < s)
            {
                continue;
            }

            var overlapStart = s > month ? s : month;
            var overlapEnd = d < monthEnd ? d : monthEnd;
            if (overlapEnd < overlapStart)
            {
                continue;
            }

            var spanDays = d.DayNumber - s.DayNumber + 1;
            var overlapDays = overlapEnd.DayNumber - overlapStart.DayNumber + 1;
            demand += card.CountedEffort * overlapDays / spanDays;
        }

        var people = steps.LastOrDefault(e => e.FromMonth <= month)?.People ?? 0;
        var perPerson = HoursPerPerson(month, hoursPerWeek);
        var supply = people * perPerson;
        return new PlanMonth(month, Round(demand), Round(supply), Round(demand / perPerson), people);
    }

    /// <summary>The projects' months added up. Mirrored by <c>sumMonths</c> in demand.ts.</summary>
    private static List<PlanMonth> Totals(IReadOnlyList<DateOnly> months, IReadOnlyList<PlanProject> projects, decimal hoursPerWeek) =>
        months.Select((m, i) =>
        {
            var demand = projects.Sum(p => p.Months[i].DemandHours);
            var supply = projects.Sum(p => p.Months[i].SupplyHours);
            var perPerson = HoursPerPerson(m, hoursPerWeek);
            return new PlanMonth(m, demand, supply, Round(demand / perPerson), Round(supply / perPerson));
        }).ToList();

    /// <summary>Hours one person gives in a month: hours per week × days in month / 7 (ADR-008).</summary>
    private static decimal HoursPerPerson(DateOnly month, decimal hoursPerWeek) =>
        hoursPerWeek * DateTime.DaysInMonth(month.Year, month.Month) / 7m;

    /// <summary>The budget's share for the days of its period up to and including <paramref name="today"/>.</summary>
    internal static decimal? PaceHours(decimal hours, DateOnly? from, DateOnly? to, DateOnly today)
    {
        if (from is not { } first || to is not { } last)
        {
            return null;
        }

        var days = last.DayNumber - first.DayNumber + 1;
        return Round(hours * Math.Clamp(today.DayNumber - first.DayNumber + 1, 0, days) / days);
    }

    internal static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static bool AppliesTo(MilestoneResponse milestone, string projectKey) =>
        milestone.ProjectKey is null || milestone.ProjectKey == projectKey;

    private static IEnumerable<DateOnly> Months(DateOnly from, DateOnly to)
    {
        for (var m = from; m <= to; m = m.AddMonths(1))
        {
            yield return m;
        }
    }
}
