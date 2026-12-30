using System.Globalization;
using Kupro.Api.Features.Issues;

namespace Kupro.Api.Features.Decisions;

/// <summary>The rules for a decision's content (ADR-008), without a database. MCP doesn't check the DTOs' annotations.</summary>
public static class DecisionRules
{
    public const int MaxQuestion = 500;
    public const int MaxTitle = 300;
    public const int MaxText = 2_000;
    public const int MinOptions = 2;
    public const int MaxOptions = 10;
    public const int MaxCode = 20;
    public const int MaxProposed = 20;
    public const int MaxPerIssue = 100;

    public static string Name(int number) => string.Create(CultureInfo.InvariantCulture, $"D{number}");

    public static string Letter(int option) => ((char)('A' + option)).ToString();

    /// <summary><c>D1</c>, or just <c>1</c>.</summary>
    public static int? ParseNumber(string? decision)
    {
        var digits = decision?.Trim() ?? "";
        digits = digits.StartsWith('D') || digits.StartsWith('d') ? digits[1..] : digits;
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : null;
    }

    /// <summary><c>D1</c> on the issue it is said on, or <c>KUP-12 D1</c>.</summary>
    public static (string? Key, int Number)? ParseReference(string reference)
    {
        reference = reference.Trim();
        var space = reference.LastIndexOf(' ');
        return ParseNumber(reference[(space + 1)..]) is { } number ? (space < 0 ? null : reference[..space].Trim(), number) : null;
    }

    public static DecisionState StateOf(DateTimeOffset? decidedAt, bool replaced) =>
        replaced ? DecisionState.Replaced : decidedAt is null ? DecisionState.Open : DecisionState.Decided;

    /// <summary>A proposal's content as it is stored. <paramref name="where"/> goes before the field in an error.</summary>
    public static IssueResult<DecisionContent> Read(ProposeDecisionRequest? request, string where = "")
    {
        if (request is null)
        {
            return new IssueError("invalid_decision", $"{where}The decision is empty.");
        }

        var check = new Check(where);
        var options = check.Options(request.Options);
        var content = new DecisionContent(
            check.Text(request.Question, "question", MaxQuestion),
            check.Text(request.WhyItMatters, "whyItMatters"),
            options,
            check.Proposal(request.Proposal, options.Count),
            check.Optional(request.RevisitIf, "revisitIf"),
            check.Code(request.Code));
        return check.Error is { } error ? error : content;
    }

    /// <summary>A decision's content with an update applied.</summary>
    public static IssueResult<DecisionContent> Apply(DecisionContent current, UpdateDecisionRequest change)
    {
        var check = new Check("");
        if (change.Options is not null && change.Proposal is null)
        {
            check.Fail("options need proposal with them: its letter may point at another option now.");
        }

        var options = change.Options is null ? current.Options : check.Options(change.Options);
        var content = new DecisionContent(
            change.Question is null ? current.Question : check.Text(change.Question, "question", MaxQuestion),
            change.WhyItMatters is null ? current.WhyItMatters : check.Text(change.WhyItMatters, "whyItMatters"),
            options,
            change.Proposal is null ? current.Proposal : check.Proposal(change.Proposal, options.Count),
            change.RevisitIf is null ? current.RevisitIf : check.Optional(change.RevisitIf, "revisitIf"),
            change.Code is null ? current.Code : check.Code(change.Code));
        return check.Error is { } error ? error : content;
    }

    /// <summary>The outcome's letter, text and reason: one of the options, or something else in words.</summary>
    public static IssueResult<PickedOutcome> Pick(IReadOnlyList<DecisionOption> options, DecideRequest request)
    {
        var check = new Check("");
        var reason = check.Text(request.Reason, "reason");
        if (string.IsNullOrWhiteSpace(request.Option) == string.IsNullOrWhiteSpace(request.Text))
        {
            check.Fail("send the option's letter, or text when the outcome is none of the options.");
        }

        var letter = string.IsNullOrWhiteSpace(request.Option) ? null : check.Letter(request.Option, "option", options.Count);
        var text = letter is null ? check.Optional(request.Text, "text") : null;
        return check.Error is { } error ? error : new PickedOutcome(letter, letter is null ? text! : options[letter[0] - 'A'].Title, reason);
    }

    /// <summary>Cleans what it is given and keeps the first thing that is wrong.</summary>
    private sealed class Check(string where)
    {
        public IssueError? Error { get; private set; }

        public void Fail(string detail) => Error ??= new IssueError("invalid_decision", where + detail);

        public string? Optional(string? value, string field, int max = MaxText)
        {
            value = value?.Trim();
            if (value?.Length > max)
            {
                Fail($"{field} is {value.Length} characters; the most is {max}.");
            }

            return string.IsNullOrEmpty(value) ? null : value;
        }

        public string Text(string? value, string field, int max = MaxText)
        {
            if (Optional(value, field, max) is { } text)
            {
                return text;
            }

            Fail($"{field} is missing.");
            return "";
        }

        public string Letter(string? value, string field, int options)
        {
            var letter = value?.Trim().ToUpperInvariant() ?? "";
            if (letter.Length != 1 || letter[0] < 'A' || letter[0] >= 'A' + options)
            {
                Fail($"{field} must be the letter of an option, A to {DecisionRules.Letter(Math.Max(options, 1) - 1)}.");
                return "A";
            }

            return letter;
        }

        public IReadOnlyList<DecisionOption> Options(IReadOnlyList<DecisionOption>? options)
        {
            if (options is null || options.Count is < MinOptions or > MaxOptions)
            {
                Fail($"options takes {MinOptions} to {MaxOptions}. One option is not a decision.");
                return [];
            }

            return [.. options.Select((o, n) => new DecisionOption(
                Text(o?.Title, $"options[{n}].title", MaxTitle), Text(o?.Gives, $"options[{n}].gives"), Text(o?.Costs, $"options[{n}].costs")))];
        }

        public DecisionProposal Proposal(DecisionProposal? proposal, int options) =>
            new(Letter(proposal?.Option, "proposal.option", options), Text(proposal?.Reason, "proposal.reason"));

        public List<CodeReference> Code(IReadOnlyList<CodeReference>? code)
        {
            if (code?.Count > MaxCode)
            {
                Fail($"code takes at most {MaxCode} references.");
                return [];
            }

            var references = new List<CodeReference>();
            for (var n = 0; n < (code?.Count ?? 0); n++)
            {
                var read = CodeReferences.Normalize(code![n]);
                if (read.Error is { } error)
                {
                    Fail($"code[{n}]: {error.Detail}");
                }
                else
                {
                    references.Add(read.Value!);
                }
            }

            return references;
        }
    }
}

/// <summary>What a decision says, checked and cleaned.</summary>
public sealed record DecisionContent(
    string Question, string WhyItMatters, IReadOnlyList<DecisionOption> Options, DecisionProposal Proposal, string? RevisitIf, IReadOnlyList<CodeReference> Code)
{
    /// <summary>Whether an outcome or a review of <paramref name="other"/> would be about something else.</summary>
    public bool AsksTheSame(DecisionContent other) => Question == other.Question && Options.SequenceEqual(other.Options);

    /// <summary>Whether nothing but the code references differs.</summary>
    public bool SaysTheSame(DecisionContent other) =>
        AsksTheSame(other) && WhyItMatters == other.WhyItMatters && Proposal == other.Proposal && RevisitIf == other.RevisitIf;
}

/// <param name="Option">Letter; null for free text.</param>
/// <param name="Text">The option's title, or the free text.</param>
/// <param name="Reason">Why.</param>
public sealed record PickedOutcome(string? Option, string Text, string Reason);
