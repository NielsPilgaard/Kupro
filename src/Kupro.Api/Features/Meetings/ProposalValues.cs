using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kupro.Api.Data;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Workspaces;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Meetings;

/// <summary>
/// Reading and writing the values of a change that the meeting agent and voice control (task 036) propose: people, a
/// field's current value for diffs and undo, and the text around them. <see cref="HeardChanges"/> works out the change.
/// </summary>
internal static partial class ProposalValues
{
    public const int MaxCandidates = 3;

    /// <summary>A member by id, full name, or a unique first name ("give it to Anna").</summary>
    public static MemberRef? MatchPerson(IReadOnlyList<MemberRef> people, string value)
    {
        if (Guid.TryParse(value, out var memberId))
        {
            return people.FirstOrDefault(p => p.Id == memberId);
        }

        var exact = people.Where(p => p.Name.Equals(value, StringComparison.OrdinalIgnoreCase)).ToList();
        var first = people.Where(p => p.Name.Split(' ')[0].Equals(value.Split(' ')[0], StringComparison.OrdinalIgnoreCase)).ToList();
        return (exact.Count == 1 ? exact : first.Count == 1 ? first : []).SingleOrDefault();
    }

    public static Task<List<MemberRef>> PeopleAsync(KuproDbContext db, CancellationToken ct) =>
        db.Members.AsNoTracking().Where(m => m.Status == MemberStatus.Active).Select(MemberRefs.Projection(db)).ToListAsync(ct);

    /// <summary>The field's current canonical value, for diffs and undo.</summary>
    public static async Task<string?> CurrentAsync(KuproDbContext db, Guid issueId, ProposalOperation operation, CancellationToken ct)
    {
        var issue = await db.Issues.AsNoTracking().Where(i => i.Id == issueId)
            .Select(i => new { i.State, i.SprintId, i.AssigneeId, i.Effort, i.Title }).SingleOrDefaultAsync(ct);
        return issue is null ? null : operation switch
        {
            ProposalOperation.State => Camel(issue.State),
            ProposalOperation.Sprint => issue.SprintId?.ToString() ?? "none",
            ProposalOperation.Assignee => issue.AssigneeId?.ToString() ?? "none",
            ProposalOperation.Estimate => issue.Effort?.ToString(CultureInfo.InvariantCulture) ?? "none",
            ProposalOperation.Title => issue.Title,
            _ => null,
        };
    }

    /// <summary>A value as people read it: sprint and member names; null for "none".</summary>
    public static string? Display(ProposalOperation operation, string? value, IReadOnlyDictionary<Guid, string> sprints,
        IReadOnlyDictionary<Guid, MemberRef> members) => value switch
        {
            null => null,
            _ when operation == ProposalOperation.Title => value,
            "none" => null,
            _ when operation == ProposalOperation.Sprint && Guid.TryParse(value, out var id) => sprints.GetValueOrDefault(id),
            _ when operation == ProposalOperation.Assignee && Guid.TryParse(value, out var id) => members.GetValueOrDefault(id)?.Name,
            _ => value,
        };

    /// <summary>The sprint and member ids among values, to look up the names <see cref="Display"/> needs.</summary>
    public static List<Guid> Ids(IEnumerable<string?> values) =>
        values.Select(v => Guid.TryParse(v, out var id) ? id : (Guid?)null).OfType<Guid>().ToList();

    /// <summary>The issue change a field operation makes, as <c>PATCH /issues/{key}</c> takes it.</summary>
    public static UpdateIssueRequest Change(ProposalOperation operation, string value) => operation switch
    {
        ProposalOperation.State => new UpdateIssueRequest(State: Enum.Parse<IssueState>(value, ignoreCase: true)),
        ProposalOperation.Sprint when value == "none" => new UpdateIssueRequest(Clear: [IssueField.Sprint]),
        ProposalOperation.Sprint => new UpdateIssueRequest(Sprint: value),
        ProposalOperation.Assignee when value == "none" => new UpdateIssueRequest(Clear: [IssueField.Assignee]),
        ProposalOperation.Assignee => new UpdateIssueRequest(Assignee: value),
        ProposalOperation.Estimate when value == "none" => new UpdateIssueRequest(Clear: [IssueField.Effort]),
        ProposalOperation.Estimate => new UpdateIssueRequest(Effort: decimal.Parse(value, CultureInfo.InvariantCulture)),
        ProposalOperation.Title => new UpdateIssueRequest(Title: value),
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Not a field change."),
    };

    /// <summary>"kup 12" and "kup-12" in speech become KUP-12. Best effort: on a timeout the text stays as heard.</summary>
    public static string NormalizeKeys(string text, string projectKey)
    {
        try
        {
            return Regex.Replace(text, $@"\b{Regex.Escape(projectKey)}[\s-]?(\d+)\b", m => $"{projectKey}-{m.Groups[1].Value}",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        }
        catch (RegexMatchTimeoutException)
        {
            return text;
        }
    }

    public static bool IsIssueKey(string text) => IssueKey().IsMatch(text);

    /// <summary>Quotes around the whole text off; quotes inside it ("Fjern “beta”") stay.</summary>
    public static string Unquote(string value) =>
        Quoted().Match(value.Trim()) is { Success: true } quoted ? quoted.Groups["text"].Value.Trim() : value.Trim();

    /// <summary>A value as a model gave it: quotes off, and a title without the "please" said after it.</summary>
    public static string Heard(ProposalOperation operation, string value) =>
        Unquote(operation == ProposalOperation.Title ? WithoutThanks(value) : value);

    /// <summary>"Dark mode, please" → "Dark mode".</summary>
    public static string WithoutThanks(string title) => Thanks().Replace(title.Trim(), "");

    public static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    public static string Camel<T>(T value) where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    [GeneratedRegex(@"^[A-Z][A-Z0-9]{1,9}-\d+$")]
    private static partial Regex IssueKey();

    /// <summary>In single quotes an apostrophe inside a word is fine, another quote isn't: "'Beta' og 'Gamma'" stays whole.</summary>
    [GeneratedRegex(@"^(?:[""“”„«»](?<text>[^""“”„«»]+)[""“”«»]|['‘’‚](?<text>(?:[^""“”„«»'‘’‚]|(?<=\w)['’](?=\w))+)['‘’])$")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"(?:,\s*(?:tak|please|thanks|venligst)|\s+please)[.!]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Thanks();
}
