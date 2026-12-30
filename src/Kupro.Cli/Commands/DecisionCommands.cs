using System.CommandLine;
using System.Globalization;
using Kupro.Cli.Api.Models;

namespace Kupro.Cli.Commands;

/// <summary>issue decision list|propose|update|decide|reopen (task 091).</summary>
internal static class DecisionCommands
{
    public static Command Build()
    {
        var decision = new Command("decision", "Decisions on an issue: options, a proposal, and the outcome a person picks.");
        decision.Subcommands.Add(List());
        decision.Subcommands.Add(Propose());
        decision.Subcommands.Add(Update());
        decision.Subcommands.Add(Decide());
        decision.Subcommands.Add(Reopen());
        return decision;
    }

    private static Command List()
    {
        var key = IssueCommands.KeyArgument();
        return new ApiCommand("list", "Show an issue's decisions with their options and outcomes.", "listDecisions") { key }
            .Handle(async (c, ct) =>
            {
                var decisions = await (await c.InWorkspaceAsync(ct)).Issues[c.Get(key)].Decisions.GetAsync(cancellationToken: ct) ?? [];
                if (c.Out.Json || decisions.Count == 0)
                {
                    await c.Out.ListAsync(decisions, ["DECISION", "STATE", "QUESTION"], d => [d.Number, State(d), d.Question]);
                    return;
                }

                await c.Out.Writer.WriteLineAsync(string.Join("\n\n", decisions.Select(Describe)).AsMemory(), ct);
            });
    }

    private static Command Propose()
    {
        var key = IssueCommands.KeyArgument();
        var file = IssueCommands.FileOption("JSON: { \"items\": [{ \"question\", \"whyItMatters\", \"options\": [{ \"title\", \"gives\", \"costs\" }, ...], "
            + "\"proposal\": { \"option\": \"A\", \"reason\" }, \"revisitIf\", \"code\": [{ \"repo\", \"commit\", \"path\", \"lines\" }], \"replaces\" }, ...] } (up to 20).");
        return new ApiCommand("propose", "Add open decisions to an issue from JSON, all-or-nothing. A person decides them.", "proposeDecisions") { key, file }
            .Handle(async (c, ct) =>
            {
                var request = await IssueCommands.ReadJsonAsync(c.Get(file)!, ProposeDecisionsRequest.CreateFromDiscriminatorValue, ct);
                var added = await (await c.InWorkspaceAsync(ct)).Issues[c.Get(key)].Decisions.PostAsync(request, cancellationToken: ct) ?? [];
                await c.Out.ListAsync(added, ["DECISION", "QUESTION"], d => [$"{d.Key} {d.Number}", d.Question]);
            });
    }

    private static Command Update()
    {
        var key = IssueCommands.KeyArgument();
        var number = NumberArgument();
        var file = IssueCommands.FileOption("JSON with the fields to change, as for propose. Send all the options, with proposal.");
        return new ApiCommand("update", "Change a decision from JSON. A new question or new options reopen a decided one.", "updateDecision") { key, number, file }
            .Handle(async (c, ct) =>
            {
                var request = await IssueCommands.ReadJsonAsync(c.Get(file)!, UpdateDecisionRequest.CreateFromDiscriminatorValue, ct);
                var updated = await (await c.InWorkspaceAsync(ct)).Issues[c.Get(key)].Decisions[c.Get(number)].PatchAsync(request, cancellationToken: ct);
                await c.Out.DoneAsync(updated!, $"Updated {updated!.Key} {updated.Number} ({State(updated)}).");
            });
    }

    private static Command Decide()
    {
        var key = IssueCommands.KeyArgument();
        var number = NumberArgument();
        var option = new Option<string?>("--option", "-o") { Description = "Letter of the option picked, e.g. A." };
        var text = new Option<string?>("--text") { Description = "An outcome that is none of the options." };
        var reason = new Option<string>("--reason", "-r") { Description = "Why.", Required = true };
        var ifVersion = new Option<int?>("--if-version") { Description = "The decision's version you read. Refuses if its question or options have changed since." };
        return new ApiCommand("decide", "Decide: pick an option, or say something else, with the reason. An agent token can't.", "decide")
            { key, number, option, text, reason, ifVersion }
            .Handle(async (c, ct) =>
            {
                var decided = await (await c.InWorkspaceAsync(ct)).Issues[c.Get(key)].Decisions[c.Get(number)].Outcome.PutAsync(
                    new DecideRequest { Option = c.Get(option), Text = c.Get(text), Reason = c.Get(reason), IfVersion = c.Get(ifVersion) }, cancellationToken: ct);
                await c.Out.DoneAsync(decided!, $"Decided {decided!.Key} {decided.Number}: {decided.Outcome?.Text}");
            });
    }

    private static Command Reopen()
    {
        var key = IssueCommands.KeyArgument();
        var number = NumberArgument();
        return new ApiCommand("reopen", "Take a decision back. Its outcome is kept as an earlier one.", "reopenDecision") { key, number }
            .Handle(async (c, ct) =>
            {
                var reopened = await (await c.InWorkspaceAsync(ct)).Issues[c.Get(key)].Decisions[c.Get(number)].Outcome.DeleteAsync(cancellationToken: ct);
                await c.Out.DoneAsync(reopened!, $"Reopened {reopened!.Key} {reopened.Number}.");
            });
    }

    private static Argument<string> NumberArgument() => new("decision") { Description = "The decision's number, e.g. D1." };

    private static string State(DecisionResponse d) => Cli.Dashed(d.State.ToString()!);

    private static string Describe(DecisionResponse d)
    {
        var lines = new List<string>
        {
            $"{d.Key} {d.Number} [{State(d)}, version {d.Version}] {d.Question}",
            $"  Why it matters: {d.WhyItMatters}",
        };
        foreach (var o in d.Options ?? [])
        {
            lines.Add($"  {o.Letter}: {o.Title}");
            lines.Add($"     Gives: {o.Gives}");
            lines.Add($"     Costs: {o.Costs}");
        }

        lines.Add($"  Proposal: {d.Proposal?.Option}. {d.Proposal?.Reason}");
        if (d.Outcome is { } outcome)
        {
            lines.Add($"  Outcome: {Picked(outcome)} ({outcome.By?.Name}, {Day(outcome.At)}, via {outcome.Via?.ToString()?.ToLowerInvariant()})");
        }

        void Add(string label, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                lines.Add($"  {label}: {value}");
            }
        }

        Add("Revisit if", d.RevisitIf);
        Add("Replaces", d.Replaces);
        Add("Replaced by", d.ReplacedBy);
        foreach (var code in d.Code ?? [])
        {
            Add("Code", code.Url ?? $"{code.Path}{(code.Lines is { } at ? ":" + at : "")} at {code.Commit?[..10]} ({code.Repo})");
        }

        foreach (var earlier in d.Earlier ?? [])
        {
            Add("Earlier outcome", $"{Picked(earlier.Outcome!)} (reopened {Day(earlier.ReopenedAt)} by {earlier.ReopenedBy?.Name})");
        }

        return string.Join('\n', lines);
    }

    private static string Picked(DecisionOutcome outcome) => $"{(outcome.Option is { } letter ? letter + ": " : "")}{outcome.Text}. {outcome.Reason}";

    private static string? Day(DateTimeOffset? at) => at?.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
