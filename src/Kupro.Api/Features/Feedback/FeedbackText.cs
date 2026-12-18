using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Kupro.Api.Features.Feedback;

/// <summary>
/// Replaces personal data in what a reporter wrote before members see it (task 047): emails, CPR-, card- and
/// phone-shaped numbers. A host that knows its own data better sends its own redacted copy instead.
/// </summary>
internal static partial class FeedbackRedaction
{
    public static string Redact(string text)
    {
        text = Email().Replace(text, "[email]");
        text = Cpr().Replace(text, "[CPR]");
        text = Card().Replace(text, "[card]");
        return Phone().Replace(text, "[phone]");
    }

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+")]
    private static partial Regex Email();

    /// <summary>DDMMYY-SSSS, with or without the dash.</summary>
    [GeneratedRegex(@"(?<![\w-])[0-3]\d[01]\d\d\d-?\d{4}(?![\w-])")]
    private static partial Regex Cpr();

    /// <summary>13 to 19 digits, in groups separated by spaces or dashes.</summary>
    [GeneratedRegex(@"(?<![\w-])\d(?:[ -]?\d){12,18}(?![\w-])")]
    private static partial Regex Card();

    /// <summary>8 to 14 digits, optionally with a country code and spaces (+45 12 34 56 78). Dashes are left: dates use them.</summary>
    [GeneratedRegex(@"(?<![\w+-])\+?\d{2}(?: ?\d{2}){3,6}(?![\w-])")]
    private static partial Regex Phone();
}

/// <summary>The issue a feedback report becomes: a title from its first line and a Markdown body members can read.</summary>
internal static class FeedbackIssue
{
    private const int MaxTitle = 120;

    public static string Title(string description)
    {
        var line = description.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "Feedback";
        if (line.Length <= MaxTitle)
        {
            return line;
        }

        var cut = line.LastIndexOf(' ', MaxTitle - 1);
        return string.Concat(line.AsSpan(0, cut > MaxTitle / 2 ? cut : MaxTitle - 1), "…");
    }

    /// <summary>The description, the masked screenshot, the browser and the last actions, all already redacted.</summary>
    public static string Body(string description, Guid? screenshot, bool screenshotDropped, FeedbackRequest request)
    {
        var body = new StringBuilder(description.Trim()).Append("\n\n");
        if (screenshot is { } id)
        {
            body.Append(CultureInfo.InvariantCulture, $"![Screenshot](attachment:{id})\n\n");
        }
        else if (screenshotDropped)
        {
            body.Append("_The screenshot wasn't kept: this server has no file storage._\n\n");
        }

        if (request.Mark is { } mark)
        {
            body.Append(CultureInfo.InvariantCulture,
                $"Marked spot: {mark.X * 100:0} % from the left, {mark.Y * 100:0} % from the top.\n\n");
        }

        if (Context(request.Context, request.Reporter) is { Count: > 0 } facts)
        {
            body.Append("### Browser and screen\n\n");
            foreach (var (label, value) in facts)
            {
                body.Append(CultureInfo.InvariantCulture, $"- {label}: {value}\n");
            }

            body.Append('\n');
        }

        if (request.Actions is { Count: > 0 } actions)
        {
            body.Append("### Last actions\n\n| Time (UTC) | What | |\n|---|---|---|\n");
            foreach (var action in actions)
            {
                body.Append(CultureInfo.InvariantCulture,
                    $"| {action.At.UtcDateTime:HH:mm:ss} | {action.Kind.ToString().ToLowerInvariant()} | {Cell(FeedbackRedaction.Redact(action.Label))} |\n");
            }

            body.Append('\n');
        }

        if (request.Outline is { Length: > 0 } outline)
        {
            var fence = new string('`', Math.Max(3, LongestRun(outline, '`') + 1));
            body.Append(CultureInfo.InvariantCulture,
                $"<details><summary>Page outline</summary>\n\n{fence}json\n{FeedbackRedaction.Redact(outline)}\n{fence}\n\n</details>\n");
        }

        return body.ToString().TrimEnd() + "\n";
    }

    private static List<(string Label, string Value)> Context(FeedbackContext? context, FeedbackReporter? reporter)
    {
        var facts = new List<(string, string)>();
        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                facts.Add((Inline(label), Inline(value)));
            }
        }

        if (context is not null)
        {
            Add("Page", context.Route is { Length: > 0 } route ? Code(route) : null);
            Add("Browser", string.Join(" on ", new[] { context.Browser, context.Os }.Where(v => !string.IsNullOrWhiteSpace(v))));
            var screen = new List<string>();
            if (context.ViewportWidth is { } w && context.ViewportHeight is { } h)
            {
                screen.Add(string.Create(CultureInfo.InvariantCulture, $"{w} × {h}"));
            }

            if (context.PixelRatio is { } ratio)
            {
                screen.Add(string.Create(CultureInfo.InvariantCulture, $"×{ratio:0.##}"));
            }

            if (context.ColorScheme is { } scheme)
            {
                screen.Add(scheme);
            }

            Add("Screen", string.Join(", ", screen));
            Add("Language", string.Join(", ", new[] { context.Locale, context.TimeZone }.Where(v => !string.IsNullOrWhiteSpace(v))));
            Add("Version", context.AppVersion);
            foreach (var (key, value) in context.Extra ?? new Dictionary<string, string>())
            {
                Add(key, FeedbackRedaction.Redact(value));
            }
        }

        // The name only: the email stays with the Owners' copy.
        Add("Reporter", reporter?.Name);
        return facts;
    }

    private static string Inline(string value) => value.ReplaceLineEndings(" ").Trim();

    private static string Code(string value)
    {
        var ticks = new string('`', LongestRun(value, '`') + 1);
        return $"{ticks}{(value.StartsWith('`') || value.EndsWith('`') ? $" {value} " : value)}{ticks}";
    }

    private static string Cell(string value) => Inline(value).Replace("|", "\\|", StringComparison.Ordinal);

    private static int LongestRun(string text, char c)
    {
        int longest = 0, run = 0;
        foreach (var ch in text)
        {
            run = ch == c ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return longest;
    }
}
