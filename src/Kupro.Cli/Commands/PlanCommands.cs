using System.CommandLine;
using System.Globalization;
using Kupro.Cli.Api.Models;
using Microsoft.Kiota.Abstractions;

namespace Kupro.Cli.Commands;

/// <summary>plan, capacity get|set, budget set|clear, milestone list|create|update|delete.</summary>
internal static class PlanCommands
{
    public static IEnumerable<Command> Build()
    {
        yield return Plan();
        yield return Capacity();
        yield return Budget();
        yield return Milestones();
    }

    private static Command Plan()
    {
        var from = new Option<string?>("--from") { Description = "First month, YYYY-MM (default: this month)." };
        var to = new Option<string?>("--to") { Description = "Last month, YYYY-MM (default: December next year)." };
        var project = new Option<string[]>("--project", "-p") { Description = "Project key; repeatable.", AllowMultipleArgumentsPerToken = true };
        var view = Cli.EnumOption<PlanView>("--view", "How much to return; summary leaves out cards and dependency rows (default: full)");
        return new ApiCommand("plan", "Demand vs supply per month: where you're short of people.", "getPlan") { from, to, project, view }
            .Handle(async (c, ct) =>
            {
                var plan = await (await c.InWorkspaceAsync(ct)).Plan.GetAsync(r =>
                {
                    r.QueryParameters.From = c.Get(from) is { } f ? ParseMonth(f) : null;
                    r.QueryParameters.To = c.Get(to) is { } t ? ParseMonth(t) : null;
                    r.QueryParameters.Project = c.Get(project) is { Length: > 0 } p ? p.Select(k => k.ToUpperInvariant()).ToArray() : null;
                    r.QueryParameters.View = c.Get(view);
                }, ct);
                if (c.Out.Json)
                {
                    await c.Out.ItemAsync(plan!);
                    return;
                }

                await c.Out.ListAsync(plan!.Totals ?? [], ["MONTH", "NEEDS", "HAS", "GAP"], m =>
                    [m.Month?.ToString()?[..7], Format(m.DemandPeople), Format(m.SupplyPeople),
                        m.GapPeople > 0 ? $"short {Format(m.GapPeople)}" : m.GapPeople < 0 ? $"spare {Format(-m.GapPeople)}" : ""]);
                foreach (var m in plan.Milestones ?? [])
                {
                    // A server older than this CLI doesn't count: say nothing rather than "nothing open".
                    var open = m.OpenDue is not { } due ? "" : due.Count > 0 ? $": {due.Count} open, {Format(due.Hours)} h" : ": nothing open";
                    await c.Out.MessageAsync($"{m.Name}, {m.Date}{(m.ProjectKey is { } k ? $" ({k})" : "")}{open}");
                }

                foreach (var p in plan.Projects ?? [])
                {
                    if (p.Budget is { } b)
                    {
                        var logged = b.LoggedHours is { } l ? $", {Format(l)} h logged" : "";
                        var pace = b.PaceHours is { } e ? $", even pace {Format(e)} h by today" : "";
                        await c.Out.MessageAsync($"{p.Key}: budget {Describe(b.Hours, b.From, b.To)}: {Format(b.PlannedHours)} h planned{logged}{pace}");
                    }

                    var flags = new List<string>();
                    if (p.Health?.NoDatedWork == true) flags.Add("no dated work in the horizon");
                    if (p.Health?.CardsWithoutDates > 0) flags.Add($"{p.Health.CardsWithoutDates} cards without dates");
                    if (p.Health?.CardsWithoutEffort > 0) flags.Add($"{p.Health.CardsWithoutEffort} cards without effort");
                    if (p.Health?.FeaturesOverdue > 0) flags.Add($"{p.Health.FeaturesOverdue} features with overdue tasks");
                    if (p.Health?.FeaturesOpenByMilestone > 0) flags.Add($"{p.Health.FeaturesOpenByMilestone} features with open tasks due by a milestone");
                    if (p.Health?.FeaturesPartlyDated > 0) flags.Add($"{p.Health.FeaturesPartlyDated} features with some tasks undated");
                    if (flags.Count > 0) await c.Out.MessageAsync($"! {p.Key}: {string.Join(", ", flags)}");
                    foreach (var card in p.Cards ?? [])
                    {
                        if (card.OverdueTasks > 0) await c.Out.MessageAsync($"! {card.Key}: {card.OverdueTasks} {(card.OverdueTasks == 1 ? "task" : "tasks")} overdue");
                        if (card.OpenBy is { } by) await c.Out.MessageAsync($"! {card.Key}: {by.Tasks} {(by.Tasks == 1 ? "task" : "tasks")} due by {by.Milestone} still open");
                        if (card.SomeTasksUndated == true) await c.Out.MessageAsync($"! {card.Key}: some tasks undated");
                    }
                }

                foreach (var d in (plan.Dependencies ?? []).Where(d => d.Violated == true))
                {
                    await c.Out.MessageAsync($"! {d.Blocked} starts before its blocker {d.Blocker} is due");
                }

                if (c.Get(view) == PlanView.Summary && plan.ViolatedDependencies > 0)
                {
                    await c.Out.MessageAsync($"! {plan.ViolatedDependencies} cards start before their blocker is due");
                }
            });
    }

    private static Command Capacity()
    {
        var capacity = new Command("capacity", "People per project from a month onward.");
        var key = new Argument<string>("project") { Description = "Project key." };
        capacity.Subcommands.Add(new ApiCommand("get", "Show a project's headcount steps.", "getProjectCapacity") { key }.Handle(async (c, ct) =>
        {
            var steps = await (await c.InWorkspaceAsync(ct)).Projects[c.Get(key)!.ToUpperInvariant()].Capacity.GetAsync(cancellationToken: ct) ?? [];
            await c.Out.ListAsync(steps, ["FROM", "PEOPLE"], s => [s.FromMonth?.ToString()?[..7], Format(s.People)]);
        }));

        var steps = new Argument<string[]>("steps") { Description = "Steps like 3@2027-01 5@2027-07 (people@month). None clears." };
        steps.Arity = ArgumentArity.ZeroOrMore;
        capacity.Subcommands.Add(new ApiCommand("set", "Replace a project's headcount steps, e.g. `capacity set KUP 3@2027-01 5@2027-07`.",
            "setProjectCapacity") { key, steps }.Handle(async (c, ct) =>
        {
            var entries = (c.Get(steps) ?? []).Select(ParseStep).ToList();
            var saved = await (await c.InWorkspaceAsync(ct)).Projects[c.Get(key)!.ToUpperInvariant()].Capacity.PutAsync(
                new SetCapacityRequest { Entries = entries }, cancellationToken: ct) ?? [];
            await c.Out.ListAsync(saved, ["FROM", "PEOPLE"], s => [s.FromMonth?.ToString()?[..7], Format(s.People)]);
        }));
        return capacity;
    }

    private static Command Budget()
    {
        var budget = new Command("budget", "A project's hour budget, e.g. 11000 hours over five years. Optional.");
        var key = new Argument<string>("project") { Description = "Project key." };
        var hours = new Argument<double>("hours") { Description = "Hours in all." };
        var from = new Option<string?>("--from") { Description = "First day of the period, YYYY-MM-DD; needs --to." };
        var to = new Option<string?>("--to") { Description = "Last day of the period, YYYY-MM-DD; needs --from." };
        budget.Subcommands.Add(new ApiCommand("set", "Set or replace the budget, e.g. `budget set KUP 11000 --from 2027-01-01 --to 2031-12-31`.",
            "setProjectBudget") { key, hours, from, to }.Handle(async (c, ct) =>
        {
            var project = c.Get(key)!.ToUpperInvariant();
            var saved = await (await c.InWorkspaceAsync(ct)).Projects[project].Budget.PutAsync(new ProjectBudget
            {
                Hours = c.Get(hours),
                From = c.Get(from) is { } f ? ParseDate(f) : null,
                To = c.Get(to) is { } t ? ParseDate(t) : null,
            }, cancellationToken: ct);
            await c.Out.DoneAsync(saved!, $"Budget for {project}: {Describe(saved!.Hours, saved.From, saved.To)}.");
        }));

        budget.Subcommands.Add(new ApiCommand("clear", "Remove the budget.", "deleteProjectBudget") { key }.Handle(async (c, ct) =>
        {
            var project = c.Get(key)!.ToUpperInvariant();
            await (await c.InWorkspaceAsync(ct)).Projects[project].Budget.DeleteAsync(cancellationToken: ct);
            await c.Out.MessageAsync($"{project} has no budget now.");
        }));
        return budget;
    }

    /// <summary>"11000 h, 2027-01-01 to 2031-12-31".</summary>
    internal static string Describe(double? hours, Date? from, Date? to) =>
        $"{Format(hours)} h{(from is null ? "" : $", {from} to {to}")}";

    private static Command Milestones()
    {
        var milestone = new Command("milestone", "Dated markers on the delivery plan.");
        milestone.Subcommands.Add(new ApiCommand("list", "List milestones.", "listMilestones").Handle(async (c, ct) =>
        {
            var list = await (await c.InWorkspaceAsync(ct)).Milestones.GetAsync(cancellationToken: ct) ?? [];
            await c.Out.ListAsync(list, ["ID", "DATE", "PROJECT", "NAME"], m => [m.Id?.ToString(), m.Date?.ToString(), m.ProjectKey ?? "all", m.Name]);
        }));

        var name = new Option<string>("--name") { Description = "Name.", Required = true };
        var date = new Option<string>("--date") { Description = "Date, YYYY-MM-DD.", Required = true };
        var project = new Option<string?>("--project", "-p") { Description = "Project key; workspace-wide when omitted." };
        milestone.Subcommands.Add(new ApiCommand("create", "Add a milestone.", "createMilestone") { name, date, project }.Handle(async (c, ct) =>
        {
            var m = await (await c.InWorkspaceAsync(ct)).Milestones.PostAsync(new CreateMilestoneRequest
            {
                Name = c.Get(name),
                Date = ParseDate(c.Get(date)!),
                Project = c.Get(project)?.ToUpperInvariant(),
            }, cancellationToken: ct);
            await c.Out.DoneAsync(m!, $"Added {m!.Name} on {m.Date} ({m.Id}).");
        }));

        var id = new Argument<Guid>("id") { Description = "Milestone id." };
        var newName = new Option<string?>("--name") { Description = "New name." };
        var newDate = new Option<string?>("--date") { Description = "New date, YYYY-MM-DD." };
        milestone.Subcommands.Add(new ApiCommand("update", "Rename or move a milestone.", "updateMilestone") { id, newName, newDate }.Handle(async (c, ct) =>
        {
            var m = await (await c.InWorkspaceAsync(ct)).Milestones[c.Get(id)].PatchAsync(new UpdateMilestoneRequest
            {
                Name = c.Get(newName),
                Date = c.Get(newDate) is { } d ? ParseDate(d) : null,
            }, cancellationToken: ct);
            await c.Out.DoneAsync(m!, $"Updated {m!.Name}.");
        }));

        milestone.Subcommands.Add(new ApiCommand("delete", "Delete a milestone.", "deleteMilestone") { id }.Handle(async (c, ct) =>
        {
            await (await c.InWorkspaceAsync(ct)).Milestones[c.Get(id)].DeleteAsync(cancellationToken: ct);
            await c.Out.MessageAsync("Milestone deleted.");
        }));
        return milestone;
    }

    private static CapacityEntry ParseStep(string step)
    {
        var parts = step.Split('@');
        return parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var people)
            ? new CapacityEntry { People = people, FromMonth = ParseMonth(parts[1]) }
            : throw new CliException($"'{step}' isn't people@YYYY-MM, e.g. 3@2027-01.");
    }

    private static Date ParseMonth(string value) =>
        DateOnly.TryParseExact(value + (value.Length == 7 ? "-01" : ""), "yyyy-MM-dd", out var d)
            ? new Date(d.Year, d.Month, 1)
            : throw new CliException($"Month '{value}' isn't YYYY-MM.");

    private static Date ParseDate(string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", out var d)
            ? new Date(d.Year, d.Month, d.Day)
            : throw new CliException($"Date '{value}' isn't YYYY-MM-DD.");

    private static string Format(double? value) => (value ?? 0).ToString("0.#", CultureInfo.InvariantCulture);
}
