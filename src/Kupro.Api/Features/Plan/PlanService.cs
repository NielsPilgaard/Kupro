using System.ComponentModel.DataAnnotations;
using Kupro.Api.Data;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Realtime;
using Kupro.Api.Features.Time;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Plan;

/// <param name="FromMonth">First day of the month the headcount applies from.</param>
/// <param name="People">People working on the project from that month.</param>
public sealed record CapacityEntry(DateOnly FromMonth, [Range(0, 1000)] decimal People);

/// <param name="Entries">The full step function; replaces what was there. Empty clears it.</param>
public sealed record SetCapacityRequest([Required, MaxLength(120)] IReadOnlyList<CapacityEntry> Entries);

/// <param name="Name">Milestone name, e.g. "Launch".</param>
/// <param name="Date">The date it marks.</param>
/// <param name="Project">Project key; workspace-wide when omitted.</param>
public sealed record CreateMilestoneRequest(
    [Required, StringLength(100, MinimumLength = 1)] string Name, DateOnly Date, [StringLength(10)] string? Project = null);

/// <param name="Name">New name.</param>
/// <param name="Date">New date.</param>
public sealed record UpdateMilestoneRequest([StringLength(100, MinimumLength = 1)] string? Name = null, DateOnly? Date = null);

/// <param name="ProjectKey">Project key, or null for a workspace-wide milestone.</param>
public sealed record MilestoneResponse(Guid Id, string Name, DateOnly Date, string? ProjectKey);

/// <summary>Work that must be finished by a date and isn't: not done, not canceled.</summary>
/// <param name="Count">Issues of any type.</param>
/// <param name="Hours">Their estimates, nothing counted twice: a feature's estimate covers its tasks, estimated features cover their epic.</param>
public sealed record OpenWork(int Count, decimal Hours);

/// <param name="ProjectKey">Project key, or null for a workspace-wide milestone.</param>
/// <param name="OpenDue">Open issues due on or before the date, overdue ones included: in the milestone's project, or in the
/// plan's projects for a workspace-wide one. Search finds them with <c>due:&lt;=</c> and the date.</param>
public sealed record PlanMilestone(Guid Id, string Name, DateOnly Date, string? ProjectKey, OpenWork OpenDue);

/// <param name="Milestone">Name of the milestone.</param>
/// <param name="Date">Its date.</param>
/// <param name="Tasks">The feature's open tasks due on or before it.</param>
public sealed record OpenByMilestone(string Milestone, DateOnly Date, int Tasks);

/// <param name="Effort">The card's own estimate in hours.</param>
/// <param name="CountedEffort">Hours this card adds to demand: an epic's estimate only counts when none of its features
/// is estimated; a feature without its own estimate counts its tasks.</param>
/// <param name="Done">Done children.</param>
/// <param name="Total">All children.</param>
/// <param name="OpenBy">Features only: the first milestone in the horizon that open tasks are due by; null when there is none.</param>
/// <param name="SomeTasksUndated">Features only: some open tasks have a due date and some don't.</param>
/// <param name="OverdueTasks">Features only: open tasks whose due date has passed.</param>
public sealed record PlanCard(
    string Key,
    string Title,
    IssueType Type,
    IssueState State,
    string ProjectKey,
    string? ParentKey,
    DateOnly? StartDate,
    DateOnly? DueDate,
    decimal? Effort,
    decimal CountedEffort,
    int Done,
    int Total,
    OpenByMilestone? OpenBy = null,
    bool SomeTasksUndated = false,
    int OverdueTasks = 0);

/// <param name="Month">First day of the month.</param>
/// <param name="DemandHours">Effort scheduled in the month (each card spread evenly over its days).</param>
/// <param name="SupplyHours">People × hours per week × weeks in the month.</param>
/// <param name="DemandPeople">Demand expressed as people for the month.</param>
/// <param name="SupplyPeople">People available.</param>
public sealed record PlanMonth(DateOnly Month, decimal DemandHours, decimal SupplyHours, decimal DemandPeople, decimal SupplyPeople)
{
    /// <summary>People short (positive) or spare (negative).</summary>
    public decimal GapPeople => DemandPeople - SupplyPeople;
}

/// <param name="NoDatedWork">No epic or feature with dates in the horizon.</param>
/// <param name="CardsWithoutEffort">Epics/features with no hours counted.</param>
/// <param name="CardsWithoutDates">Epics/features missing a start or due date.</param>
/// <param name="FeaturesOpenByMilestone">Features with open tasks due by a milestone in the horizon.</param>
/// <param name="FeaturesPartlyDated">Features where some open tasks have a due date and some don't.</param>
/// <param name="FeaturesOverdue">Features with open tasks whose due date has passed.</param>
public sealed record PlanHealth(
    bool NoDatedWork, int CardsWithoutEffort, int CardsWithoutDates, int FeaturesOpenByMilestone, int FeaturesPartlyDated, int FeaturesOverdue);

/// <summary>A project's hour budget and what it has used. Covers the whole project, not only the plan's horizon.</summary>
/// <param name="Hours">The budget.</param>
/// <param name="From">First day of its period; null when it has none.</param>
/// <param name="To">Last day of its period.</param>
/// <param name="PlannedHours">Estimates on the project's issues, canceled ones left out and nothing counted twice.</param>
/// <param name="PaceHours">What an even pace through the period would have used by today; null without a period.</param>
/// <param name="LoggedHours">Time logged in the period. Only for Owners, and only when time registration is on (ADR-021).</param>
public sealed record PlanBudget(
    decimal Hours, DateOnly? From, DateOnly? To, decimal PlannedHours, decimal? PaceHours, decimal? LoggedHours = null);

/// <param name="Budget">Hour budget and its use; null when the project has none.</param>
public sealed record PlanProject(
    string Key,
    string Name,
    ProjectColor Color,
    IReadOnlyList<CapacityEntry> Capacity,
    IReadOnlyList<PlanMonth> Months,
    IReadOnlyList<PlanCard> Cards,
    PlanHealth Health,
    PlanBudget? Budget = null);

/// <param name="Blocker">Issue that blocks.</param>
/// <param name="Blocked">Issue that waits.</param>
/// <param name="Violated">The blocker is due after the blocked card starts.</param>
public sealed record PlanDependency(string Blocker, string Blocked, bool Violated);

/// <param name="From">First month in the horizon.</param>
/// <param name="To">Last month in the horizon.</param>
/// <param name="HoursPerWeek">Workspace hours per person per week used for supply.</param>
/// <param name="Totals">Per month across the listed projects.</param>
/// <param name="Dependencies">Dependencies between cards; empty in the summary view.</param>
/// <param name="ViolatedDependencies">How many dependencies are violated.</param>
public sealed record PlanResponse(
    DateOnly From,
    DateOnly To,
    decimal HoursPerWeek,
    IReadOnlyList<PlanProject> Projects,
    IReadOnlyList<PlanMonth> Totals,
    IReadOnlyList<PlanMilestone> Milestones,
    IReadOnlyList<PlanDependency> Dependencies,
    int ViolatedDependencies);

public enum PlanView
{
    /// <summary>Everything, cards included.</summary>
    Full,

    /// <summary>No cards or dependency rows. Per-project months only when the request names projects, so the size doesn't grow with the workspace.</summary>
    Summary,
}

/// <summary>
/// The delivery plan (task 011, docs/delivery-plan.md): a read model over issues plus milestones and project capacity,
/// which this service owns. Demand is spread evenly over each card's days (OQ-3).
/// </summary>
public sealed class PlanService(
    IDbContextFactory<KuproDbContext> dbFactory, WorkspaceContext workspace, RealtimeEvents realtime, WorkspaceCache cache, TimeService time,
    TimeProvider clock)
{
    /// <summary>A source version that becomes a milestone, in the caller's context so it commits with what the import recorded about it.</summary>
    internal Milestone AddImportedMilestone(KuproDbContext db, Guid projectId, string name, DateOnly date)
    {
        var milestone = new Milestone
        {
            Id = Guid.CreateVersion7(),
            WorkspaceId = workspace.RequireWorkspaceId(),
            ProjectId = projectId,
            Name = name,
            Date = date,
            CreatedAt = clock.GetUtcNow(),
        };
        db.Milestones.Add(milestone);
        return milestone;
    }

    public async Task<IssueResult<PlanResponse>> GetPlanAsync(DateOnly? from, DateOnly? to, string[]? projectKeys, PlanView view, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var start = MonthOf(from ?? today);
        var end = MonthOf(to ?? new DateOnly(today.Year + 1, 12, 1));
        if (end < start || (end.Year - start.Year) * 12 + end.Month - start.Month > 60)
        {
            return new IssueError("invalid_horizon", "The horizon must run forward and span at most 5 years.");
        }

        var keys = (projectKeys ?? []).Select(k => k.ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal).ToArray();
        var plan = await cache.GetOrSetAsync(
            $"plan:{today:yyyy-MM-dd}:{start:yyyy-MM}:{end:yyyy-MM}:{string.Join(',', keys)}",
            (start, end, keys),
            static (services, state, token) => services.GetRequiredService<PlanService>().BuildPlanAsync(state.start, state.end, state.keys, token),
            // A plan with 1,000 cards serializes to 244 KB, so about 4 cards per KB.
            static built => 1 + (built.Projects.Sum(p => p.Cards.Count) / 4),
            ct);

        // Logged time never goes in the cached plan, which every role shares: only Owners see other people's (ADR-021).
        if (workspace.Role == WorkspaceRole.Owner && plan.Projects.Any(p => p.Budget is not null))
        {
            plan = WithLogged(plan, await time.LoggedOnBudgetsAsync(ct));
        }

        // The cached plan is shared between requests: `with` copies, nothing here may change it.
        return view == PlanView.Summary ? Summarize(plan, named: keys.Length > 0) : plan;
    }

    private static PlanResponse WithLogged(PlanResponse plan, IReadOnlyDictionary<string, int>? minutes) => minutes is null ? plan : plan with
    {
        Projects = plan.Projects.Select(p => p.Budget is { } budget
            ? p with { Budget = budget with { LoggedHours = Round(minutes.GetValueOrDefault(p.Key) / 60m) } }
            : p).ToList(),
    };

    private static PlanResponse Summarize(PlanResponse plan, bool named) => plan with
    {
        Projects = plan.Projects.Select(p => p with { Cards = [], Months = named ? p.Months : [] }).ToList(),
        Dependencies = [],
    };

    internal async Task<PlanResponse> BuildPlanAsync(DateOnly start, DateOnly end, string[] keys, CancellationToken ct)
    {
        var months = Months(start, end).ToList();
        var horizonEnd = end.AddMonths(1).AddDays(-1);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var hoursPerWeek = await db.Workspaces.Where(w => w.Id == workspace.RequireWorkspaceId()).Select(w => w.HoursPerWeek).SingleAsync(ct);

        var projectQuery = db.Projects.AsNoTracking();
        if (keys.Length > 0)
        {
            projectQuery = projectQuery.Where(p => keys.Contains(p.Key));
        }

        var projects = await projectQuery.OrderBy(p => p.Name).Select(p => new { p.Id, p.Key, p.Name, p.Color, p.BudgetHours, p.BudgetFrom, p.BudgetTo }).ToListAsync(ct);
        var projectIds = projects.Select(p => p.Id).ToList();

        var cards = await db.Issues.AsNoTracking()
            .Where(i => projectIds.Contains(i.ProjectId) && (i.Type == IssueType.Epic || i.Type == IssueType.Feature))
            .Select(i => new { i.Id, i.Key, i.Title, i.Type, i.State, i.ProjectId, i.ParentId, i.StartDate, i.DueDate, i.Effort })
            .ToListAsync(ct);
        var cardIds = cards.Select(c => c.Id).ToList();

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

        // One grouped query for children: progress plus the task effort that backs un-estimated cards.
        var children = await db.Issues.AsNoTracking()
            .Where(i => i.ParentId != null && cardIds.Contains(i.ParentId.Value))
            .GroupBy(i => i.ParentId!.Value)
            .Select(g => new
            {
                ParentId = g.Key,
                Total = g.Count(),
                Done = g.Count(i => i.State == IssueState.Done),
                TaskEffort = g.Where(i => i.Type == IssueType.Task).Sum(i => i.Effort) ?? 0,
                LiveTaskEffort = g.Where(i => i.Type == IssueType.Task && i.State != IssueState.Canceled).Sum(i => i.Effort) ?? 0,
                OpenDatedTasks = g.Count(i => i.Type == IssueType.Task && i.DueDate != null && i.State != IssueState.Done && i.State != IssueState.Canceled),
                OverdueTasks = g.Count(i => i.Type == IssueType.Task && i.DueDate < today && i.State != IssueState.Done && i.State != IssueState.Canceled),
                OpenUndatedTasks = g.Count(i => i.Type == IssueType.Task && i.DueDate == null && i.State != IssueState.Done && i.State != IssueState.Canceled),
            })
            .ToDictionaryAsync(c => c.ParentId, ct);

        // Tasks on their own aren't cards, but their hours come out of the budget too.
        var budgeted = projects.Where(p => p.BudgetHours is not null).Select(p => p.Id).ToList();
        var looseEffort = budgeted.Count == 0 ? [] : await db.Issues.AsNoTracking()
            .Where(i => budgeted.Contains(i.ProjectId) && i.Type == IssueType.Task && i.ParentId == null && i.State != IssueState.Canceled)
            .GroupBy(i => i.ProjectId)
            .Select(g => new { g.Key, Hours = g.Sum(i => i.Effort) ?? 0 })
            .ToDictionaryAsync(g => g.Key, g => g.Hours, ct);

        var capacity = await db.ProjectCapacity.AsNoTracking().Where(c => projectIds.Contains(c.ProjectId))
            .OrderBy(c => c.FromMonth).Select(c => new { c.ProjectId, c.FromMonth, c.People }).ToListAsync(ct);

        var milestones = await db.Milestones.AsNoTracking()
            .Where(m => m.Date >= start && m.Date <= horizonEnd && (m.ProjectId == null || projectIds.Contains(m.ProjectId.Value)))
            .OrderBy(m => m.Date).ThenBy(m => m.Id)
            .Select(m => new MilestoneResponse(m.Id, m.Name, m.Date, db.Projects.Where(p => p.Id == m.ProjectId).Select(p => p.Key).FirstOrDefault()))
            .ToListAsync(ct);

        // Open tasks by due date, for what is still open by each milestone. Grouped, so the size follows the features and dates.
        var lastMilestone = milestones.Count > 0 ? milestones[^1].Date : (DateOnly?)null;
        var dueTasks = lastMilestone is null ? [] : await db.Issues.AsNoTracking()
            .Where(i => projectIds.Contains(i.ProjectId) && i.Type == IssueType.Task && i.DueDate <= lastMilestone
                && i.State != IssueState.Done && i.State != IssueState.Canceled)
            .GroupBy(i => new { i.ProjectId, i.ParentId, i.DueDate })
            .Select(g => new { g.Key.ProjectId, g.Key.ParentId, DueDate = g.Key.DueDate!.Value, Count = g.Count(), Effort = g.Sum(i => i.Effort) ?? 0 })
            .ToListAsync(ct);
        var dueTasksOf = dueTasks.Where(t => t.ParentId is not null).ToLookup(t => t.ParentId!.Value);

        var dependencies = await db.IssueRelations.AsNoTracking()
            .Where(r => r.Type == RelationType.Blocks && cardIds.Contains(r.SourceId) && cardIds.Contains(r.TargetId))
            .Select(r => new { r.SourceId, r.TargetId })
            .ToListAsync(ct);

        var keyOf = cards.ToDictionary(c => c.Id, c => c.Key);
        var projectKeyOf = projects.ToDictionary(p => p.Id, p => p.Key);
        decimal? FeatureEffort(Guid id, decimal? own) =>
            own ?? (children.TryGetValue(id, out var ch) && ch.TaskEffort > 0 ? ch.TaskEffort : null);
        var featureEffortByEpic = cards.Where(c => c.Type == IssueType.Feature && c.ParentId is not null)
            .GroupBy(c => c.ParentId!.Value)
            .ToDictionary(g => g.Key, g => g.Any(f => FeatureEffort(f.Id, f.Effort) > 0));

        // Epics whose features carry the estimate: not "without effort" even though they count 0 themselves.
        var coveredEpics = cards.Where(c => c.Type == IssueType.Epic && featureEffortByEpic.GetValueOrDefault(c.Id))
            .Select(c => c.Key).ToHashSet();

        var planCards = cards.Select(c =>
        {
            var counted = c.Type == IssueType.Feature
                ? FeatureEffort(c.Id, c.Effort) ?? 0
                : featureEffortByEpic.GetValueOrDefault(c.Id) ? 0 : FeatureEffort(c.Id, c.Effort) ?? 0;
            children.TryGetValue(c.Id, out var ch);
            // A canceled feature is out of the plan, whatever its tasks say.
            var flagged = c.Type == IssueType.Feature && c.State != IssueState.Canceled;
            // Milestones are in date order, so the first with open tasks is the nearest.
            var openBy = !flagged ? null : milestones.Where(m => AppliesTo(m, projectKeyOf[c.ProjectId]))
                .Select(m => new OpenByMilestone(m.Name, m.Date, dueTasksOf[c.Id].Where(t => t.DueDate <= m.Date).Sum(t => t.Count)))
                .FirstOrDefault(m => m.Tasks > 0);
            return new PlanCard(c.Key, c.Title, c.Type, c.State, projectKeyOf[c.ProjectId],
                c.ParentId is { } p && keyOf.TryGetValue(p, out var parentKey) ? parentKey : null,
                c.StartDate, c.DueDate, c.Effort, counted, ch?.Done ?? 0, ch?.Total ?? 0,
                openBy, flagged && ch is { OpenDatedTasks: > 0, OpenUndatedTasks: > 0 },
                flagged ? ch?.OverdueTasks ?? 0 : 0);
        }).ToList();

        // What a budget is measured against: counted like demand, as if the canceled issues weren't there.
        var live = cards.Where(c => c.State != IssueState.Canceled).ToList();
        decimal LiveEffort(Guid id, decimal? own) => own ?? children.GetValueOrDefault(id)?.LiveTaskEffort ?? 0;
        var liveCovered = live.Where(c => c.Type == IssueType.Feature && c.ParentId is not null && LiveEffort(c.Id, c.Effort) > 0)
            .Select(c => c.ParentId!.Value).ToHashSet();
        decimal PlannedHours(Guid projectId) => looseEffort.GetValueOrDefault(projectId)
            + live.Where(c => c.ProjectId == projectId && !liveCovered.Contains(c.Id)).Sum(c => LiveEffort(c.Id, c.Effort));

        OpenWork OpenDue(MilestoneResponse m)
        {
            var due = live.Where(c => c.State != IssueState.Done && c.DueDate <= m.Date && AppliesTo(m, projectKeyOf[c.ProjectId])).ToList();
            // Counted like demand: an epic with estimated features has no hours of its own, and a card's estimate covers its tasks.
            var estimated = due.Where(c => c.Effort > 0 && !liveCovered.Contains(c.Id)).ToDictionary(c => c.Id, c => c.Effort!.Value);
            var tasks = dueTasks.Where(t => t.DueDate <= m.Date && AppliesTo(m, projectKeyOf[t.ProjectId])).ToList();
            var taskHours = tasks.Where(t => t.ParentId is not { } parent || !estimated.ContainsKey(parent)).Sum(t => t.Effort);
            return new OpenWork(due.Count + tasks.Sum(t => t.Count), Round(estimated.Values.Sum() + taskHours));
        }

        var planProjects = projects.Select(p =>
        {
            var projectCards = planCards.Where(c => c.ProjectKey == p.Key).OrderBy(c => c.StartDate ?? DateOnly.MaxValue).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
            var steps = capacity.Where(c => c.ProjectId == p.Id).Select(c => new CapacityEntry(c.FromMonth, c.People)).ToList();
            var projectMonths = months.Select(m => Month(m, projectCards, steps, hoursPerWeek)).ToList();
            var health = new PlanHealth(
                NoDatedWork: !projectCards.Any(c => c.StartDate <= horizonEnd && c.DueDate >= start),
                CardsWithoutEffort: projectCards.Count(c => c.CountedEffort == 0 && !coveredEpics.Contains(c.Key)),
                CardsWithoutDates: projectCards.Count(c => c.StartDate is null || c.DueDate is null),
                FeaturesOpenByMilestone: projectCards.Count(c => c.OpenBy is not null),
                FeaturesPartlyDated: projectCards.Count(c => c.SomeTasksUndated),
                FeaturesOverdue: projectCards.Count(c => c.OverdueTasks > 0));
            var budget = p.BudgetHours is not { } hours ? null : new PlanBudget(hours, p.BudgetFrom, p.BudgetTo,
                Round(PlannedHours(p.Id)), PaceHours(hours, p.BudgetFrom, p.BudgetTo, today));
            return new PlanProject(p.Key, p.Name, p.Color, steps, projectMonths, projectCards, health, budget);
        }).ToList();

        var totals = months.Select((m, i) =>
        {
            var demand = planProjects.Sum(p => p.Months[i].DemandHours);
            var supply = planProjects.Sum(p => p.Months[i].SupplyHours);
            var perPerson = HoursPerPerson(m, hoursPerWeek);
            return new PlanMonth(m, demand, supply, Round(demand / perPerson), Round(supply / perPerson));
        }).ToList();

        var cardByKey = planCards.ToDictionary(c => c.Key);
        var deps = dependencies.Select(d =>
        {
            var blocker = cardByKey[keyOf[d.SourceId]];
            var blocked = cardByKey[keyOf[d.TargetId]];
            return new PlanDependency(blocker.Key, blocked.Key,
                blocker.DueDate is { } due && blocked.StartDate is { } st && due > st);
        }).ToList();

        var planMilestones = milestones.Select(m => new PlanMilestone(m.Id, m.Name, m.Date, m.ProjectKey, OpenDue(m))).ToList();
        return new PlanResponse(start, end, hoursPerWeek, planProjects, totals, planMilestones, deps, deps.Count(d => d.Violated));
    }

    public async Task<IssueResult<IReadOnlyList<CapacityEntry>>> GetCapacityAsync(string projectKey, CancellationToken ct)
    {
        var key = projectKey.ToUpperInvariant();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var projectId = await db.Projects.Where(p => p.Key == key).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        if (projectId is null)
        {
            return new IssueError("project_not_found", $"No project {projectKey}.");
        }

        return await db.ProjectCapacity.AsNoTracking().Where(c => c.ProjectId == projectId).OrderBy(c => c.FromMonth)
            .Select(c => new CapacityEntry(c.FromMonth, c.People)).ToListAsync(ct);
    }

    /// <summary>Replaces a project's headcount steps, e.g. "3 from Jan 2027, 5 from Jul 2027".</summary>
    public async Task<IssueResult<IReadOnlyList<CapacityEntry>>> SetCapacityAsync(string projectKey, SetCapacityRequest request, CancellationToken ct)
    {
        var key = projectKey.ToUpperInvariant();
        var entries = request.Entries.Select(e => e with { FromMonth = MonthOf(e.FromMonth) }).OrderBy(e => e.FromMonth).ToList();
        if (entries.Select(e => e.FromMonth).Distinct().Count() != entries.Count)
        {
            return new IssueError("invalid_capacity", "Each month can appear once.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var projectId = await db.Projects.Where(p => p.Key == key).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        if (projectId is null)
        {
            return new IssueError("project_not_found", $"No project {projectKey}.");
        }

        db.ProjectCapacity.RemoveRange(await db.ProjectCapacity.Where(c => c.ProjectId == projectId).ToListAsync(ct));
        db.ProjectCapacity.AddRange(entries.Select(e => new ProjectCapacity
        {
            Id = Guid.CreateVersion7(),
            WorkspaceId = workspace.RequireWorkspaceId(),
            ProjectId = projectId.Value,
            FromMonth = e.FromMonth,
            People = e.People,
        }));
        await db.SaveChangesAsync(ct);
        await realtime.ChangedAsync(ChangeTopic.Plan);
        return entries;
    }

    public async Task<IReadOnlyList<MilestoneResponse>> ListMilestonesAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Milestones.AsNoTracking().OrderBy(m => m.Date)
            .Select(m => new MilestoneResponse(m.Id, m.Name, m.Date, db.Projects.Where(p => p.Id == m.ProjectId).Select(p => p.Key).FirstOrDefault()))
            .ToListAsync(ct);
    }

    public async Task<IssueResult<MilestoneResponse>> CreateMilestoneAsync(CreateMilestoneRequest request, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        Guid? projectId = null;
        if (request.Project is { } projectKey)
        {
            var key = projectKey.ToUpperInvariant();
            projectId = await db.Projects.Where(p => p.Key == key).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
            if (projectId is null)
            {
                return new IssueError("project_not_found", $"No project {projectKey}.");
            }
        }

        var milestone = new Milestone
        {
            Id = Guid.CreateVersion7(),
            WorkspaceId = workspace.RequireWorkspaceId(),
            ProjectId = projectId,
            Name = request.Name.Trim(),
            Date = request.Date,
            CreatedAt = clock.GetUtcNow(),
        };
        db.Milestones.Add(milestone);
        await db.SaveChangesAsync(ct);
        await realtime.ChangedAsync(ChangeTopic.Plan);
        return new MilestoneResponse(milestone.Id, milestone.Name, milestone.Date, request.Project?.ToUpperInvariant());
    }

    public async Task<IssueResult<MilestoneResponse>> UpdateMilestoneAsync(Guid id, UpdateMilestoneRequest request, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var milestone = await db.Milestones.SingleOrDefaultAsync(m => m.Id == id, ct);
        if (milestone is null)
        {
            return new IssueError("milestone_not_found", $"No milestone {id}.");
        }

        milestone.Name = request.Name?.Trim() ?? milestone.Name;
        milestone.Date = request.Date ?? milestone.Date;
        await db.SaveChangesAsync(ct);
        await realtime.ChangedAsync(ChangeTopic.Plan);
        var projectKey = await db.Projects.Where(p => p.Id == milestone.ProjectId).Select(p => p.Key).FirstOrDefaultAsync(ct);
        return new MilestoneResponse(milestone.Id, milestone.Name, milestone.Date, projectKey);
    }

    public async Task<bool> DeleteMilestoneAsync(Guid id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var deleted = await db.Milestones.Where(m => m.Id == id).ExecuteDeleteAsync(ct) > 0;
        if (deleted)
        {
            await realtime.ChangedAsync(ChangeTopic.Plan);
        }

        return deleted;
    }

    /// <summary>Demand and supply for one month of one project. Mirrored in web/src/features/plan/demand.ts.</summary>
    private static PlanMonth Month(DateOnly month, IReadOnlyList<PlanCard> cards, IReadOnlyList<CapacityEntry> steps, decimal hoursPerWeek)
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

    private static bool AppliesTo(MilestoneResponse milestone, string projectKey) =>
        milestone.ProjectKey is null || milestone.ProjectKey == projectKey;

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static DateOnly MonthOf(DateOnly date) => new(date.Year, date.Month, 1);

    private static IEnumerable<DateOnly> Months(DateOnly from, DateOnly to)
    {
        for (var m = from; m <= to; m = m.AddMonths(1))
        {
            yield return m;
        }
    }
}
