using System.Globalization;
using System.Text;
using Kupro.Api.Features.Decisions;

namespace Kupro.Api.Features.Issues;

/// <summary>
/// Search syntax shared by web, CLI and MCP (task 009): free text plus <c>key:value</c> filters, e.g.
/// <c>drag epics type:feature state:todo,inProgress assignee:me sprint:current</c>. Values with spaces are quoted
/// (<c>label:"needs review"</c>), with a quote inside them doubled (<c>"Workshop ""A"""</c>); list filters take commas or repeat. <c>due:</c> takes an operator and a date or a
/// milestone (<c>due:&lt;=milestone:"Workshop"</c>). <c>decision:open</c> finds issues with a decision in that state.
/// Unknown keys stay free text.
/// </summary>
public sealed record IssueSearch(IssueQuery Filters, string? Text, DueFilter? Due = null, IReadOnlyList<DecisionState>? Decisions = null)
{
    private static readonly string[] Keys = ["project", "type", "state", "assignee", "label", "sprint", "parent", "due", "decision"];

    public static IssueResult<IssueSearch> Parse(string? q)
    {
        var projects = new List<string>();
        var types = new List<IssueType>();
        var states = new List<IssueState>();
        var decisions = new List<DecisionState>();
        var single = new Dictionary<string, string>(StringComparer.Ordinal);
        var text = new List<string>();

        foreach (var token in Tokenize(q ?? ""))
        {
            var colon = token.IndexOf(':', StringComparison.Ordinal);
            var key = colon > 0 ? token[..colon].ToLowerInvariant() : null;
            if (key is null || !Keys.Contains(key))
            {
                text.Add(token);
                continue;
            }

            var value = Unquote(token[(colon + 1)..]);
            if (value.Length == 0)
            {
                return Invalid($"'{key}:' needs a value. To search for it as text, put it in quotes.");
            }

            var values = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            switch (key)
            {
                case "project":
                    projects.AddRange(values);
                    break;
                case "type":
                    foreach (var v in values)
                    {
                        if (!Enum.TryParse<IssueType>(v, ignoreCase: true, out var t) || !Enum.IsDefined(t))
                        {
                            return Invalid($"Unknown type '{v}'. Use epic, feature or task.");
                        }

                        types.Add(t);
                    }

                    break;
                case "state":
                    foreach (var v in values)
                    {
                        if (!Enum.TryParse<IssueState>(v.Replace("-", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal),
                                ignoreCase: true, out var s) || !Enum.IsDefined(s))
                        {
                            return Invalid($"Unknown state '{v}'. Use backlog, todo, inProgress, inReview, done or canceled.");
                        }

                        states.Add(s);
                    }

                    break;
                case "decision":
                    foreach (var v in values)
                    {
                        if (!Enum.TryParse<DecisionState>(v, ignoreCase: true, out var d) || !Enum.IsDefined(d))
                        {
                            return Invalid($"Unknown decision state '{v}'. Use open, decided or replaced. To search for it as text, put it in quotes.");
                        }

                        decisions.Add(d);
                    }

                    break;
                default:
                    if (!single.TryAdd(key, value))
                    {
                        return Invalid($"'{key}:' can only be given once.");
                    }

                    break;
            }
        }

        DueFilter? due = null;
        if (single.TryGetValue("due", out var dueText) && (due = DueFilter.TryParse(dueText)) is null)
        {
            return Invalid($"Unknown due date '{dueText}'. Use <=, <, >= or > with YYYY-MM-DD or milestone:\"name\", e.g. due:<=2027-01-31, or due:none. To search for it as text, put it in quotes.");
        }

        // Member and sprint ids are GUIDs, so lowercasing only normalises me/none/active.
        var sprint = single.GetValueOrDefault("sprint")?.ToLowerInvariant();
        var filters = new IssueQuery
        {
            Project = projects.Count > 0 ? [.. projects] : null,
            Type = types.Count > 0 ? [.. types] : null,
            State = states.Count > 0 ? [.. states] : null,
            Assignee = single.GetValueOrDefault("assignee")?.ToLowerInvariant(),
            Label = single.GetValueOrDefault("label"),
            Sprint = sprint == "current" ? IssueService.ActiveSprint : sprint,
            Parent = single.GetValueOrDefault("parent"),
        };
        return new IssueSearch(filters, text.Count > 0 ? string.Join(' ', text) : null, due, decisions.Count > 0 ? decisions : null);
    }

    private static IssueError Invalid(string message) => new("invalid_query", message);

    /// <summary>Splits on whitespace; double quotes group words (and are kept, so free-text phrases stay phrases).</summary>
    private static IEnumerable<string> Tokenize(string q)
    {
        var current = new StringBuilder();
        var quoted = false;
        foreach (var ch in q)
        {
            if (ch == '"')
            {
                quoted = !quoted;
                current.Append(ch);
            }
            else if (char.IsWhiteSpace(ch) && !quoted)
            {
                if (current.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                }
            }
            else
            {
                current.Append(ch);
            }
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }

    /// <summary>Drops the grouping quotes; a doubled quote inside them is a literal one.</summary>
    private static string Unquote(string value)
    {
        var result = new StringBuilder(value.Length);
        var quoted = false;
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '"')
            {
                result.Append(value[i]);
            }
            else if (quoted && i + 1 < value.Length && value[i + 1] == '"')
            {
                result.Append('"');
                i++;
            }
            else
            {
                quoted = !quoted;
            }
        }

        return result.ToString().Trim();
    }
}

public enum DueOperator
{
    None,
    On,
    Before,
    OnOrBefore,
    After,
    OnOrAfter,
}

/// <summary>A parsed <c>due:</c> filter: against a date, or a milestone whose date is looked up when the search runs.</summary>
public sealed record DueFilter(DueOperator Operator, DateOnly? Date = null, string? Milestone = null)
{
    private const string MilestonePrefix = "milestone:";

    // Longest first, so <= isn't read as < and "=2027-01-31".
    private static readonly (string Symbol, DueOperator Operator)[] Symbols =
        [("<=", DueOperator.OnOrBefore), (">=", DueOperator.OnOrAfter), ("<", DueOperator.Before), (">", DueOperator.After), ("", DueOperator.On)];

    public static DueFilter? TryParse(string value)
    {
        if (value.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return new DueFilter(DueOperator.None);
        }

        var (symbol, op) = Symbols.First(s => value.StartsWith(s.Symbol, StringComparison.Ordinal));
        var target = value[symbol.Length..].Trim();
        if (target.StartsWith(MilestonePrefix, StringComparison.OrdinalIgnoreCase))
        {
            var name = target[MilestonePrefix.Length..].Trim();
            return name.Length == 0 ? null : new DueFilter(op, Milestone: name);
        }

        return DateOnly.TryParseExact(target, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? new DueFilter(op, date)
            : null;
    }
}
