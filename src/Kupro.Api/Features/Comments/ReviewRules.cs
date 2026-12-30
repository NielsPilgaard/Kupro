using Kupro.Api.Features.Decisions;
using Kupro.Api.Features.Issues;

namespace Kupro.Api.Features.Comments;

/// <summary>The rules for a review (ADR-008), without a database. MCP doesn't check the DTOs' annotations.</summary>
public static class ReviewRules
{
    public const int MaxBody = CommentRequest.MaxBody;
    public const int MaxQuote = 2_000;
    public const int MaxReply = 2_000;
    public const int MaxFindings = 50;

    /// <summary>The review as it is stored, or the first thing that is wrong with it.</summary>
    public static IssueResult<ReviewContent> Read(SubmitReviewRequest request)
    {
        if (Text(request.Summary, "summary", MaxBody, out var summary) is { } noSummary)
        {
            return noSummary;
        }

        var sent = request.Findings ?? [];
        if (sent.Count > MaxFindings)
        {
            return Invalid($"Send at most {MaxFindings} findings.");
        }

        var findings = new List<FindingContent>();
        for (var n = 0; n < sent.Count; n++)
        {
            var read = Read(sent[n], $"findings[{n}]");
            if (read.Error is { } error)
            {
                return error;
            }

            findings.Add(read.Value!);
        }

        return new ReviewContent(summary, findings);
    }

    private static IssueResult<FindingContent> Read(FindingRequest? finding, string where)
    {
        if (Text(finding?.Body, $"{where}.body", MaxBody, out var body) is { } noBody)
        {
            return noBody;
        }

        var quote = string.IsNullOrWhiteSpace(finding!.Quote) ? null : finding.Quote.Trim();
        if (quote?.Length > MaxQuote)
        {
            return Invalid($"{where}.quote is {quote.Length} characters; the most is {MaxQuote}. Quote the words that matter.");
        }

        int? decision = null;
        if (!string.IsNullOrWhiteSpace(finding.Decision) && (decision = DecisionRules.ParseNumber(finding.Decision)) is null)
        {
            return Invalid($"{where}.decision must be the number of a decision on this issue, such as D1.");
        }

        if (finding.Code?.Count > DecisionRules.MaxCode)
        {
            return Invalid($"{where}.code takes at most {DecisionRules.MaxCode} references.");
        }

        var code = new List<CodeReference>();
        foreach (var reference in finding.Code ?? [])
        {
            var read = CodeReferences.Normalize(reference);
            if (read.Error is { } error)
            {
                return Invalid($"{where}.code[{code.Count}]: {error.Detail}");
            }

            code.Add(read.Value!);
        }

        return new FindingContent(body, quote, decision, code, finding.Blocking);
    }

    /// <summary>
    /// Whether <paramref name="quote"/> is in the description or in the decision. Spaces and line breaks count as one
    /// space, since a quote runs across the lines a text is wrapped in.
    /// </summary>
    public static bool IsIn(string quote, string? description, Decision? about)
    {
        var words = OneSpaced(quote);
        return TextsOf(description, about).Any(t => t is not null && OneSpaced(t).Contains(words, StringComparison.Ordinal));
    }

    private static IEnumerable<string?> TextsOf(string? description, Decision? about) =>
        about is null
            ? [description]
            : [description, about.Question, about.WhyItMatters, .. about.Options.SelectMany(o => new[] { o.Title, o.Gives, o.Costs }),
                about.ProposalReason, about.RevisitIf, about.OutcomeText, about.OutcomeReason];

    private static string OneSpaced(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static IssueError? Text(string? value, string field, int max, out string text)
    {
        text = value?.Trim() ?? "";
        return text.Length == 0 ? Invalid($"{field} is missing.")
            : text.Length > max ? Invalid($"{field} is {text.Length} characters; the most is {max}.")
            : null;
    }

    private static IssueError Invalid(string detail) => new("invalid_review", detail);
}

/// <summary>A review, checked and cleaned.</summary>
public sealed record ReviewContent(string Summary, IReadOnlyList<FindingContent> Findings);

/// <param name="Decision">The number of the decision it is about.</param>
public sealed record FindingContent(string Body, string? Quote, int? Decision, IReadOnlyList<CodeReference> Code, bool Blocking);
