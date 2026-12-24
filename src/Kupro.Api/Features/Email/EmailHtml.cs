using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Kupro.Api.Features.Email;

/// <summary>
/// The HTML part of an email, made from its plain-text body, so no long link is in sight. A link that ends a line takes
/// the sentence before it as its text: alone on its line or in its paragraph it is a button, after other text a small
/// link, and from there on the email is footer. Task 049 replaces this with a designed layout.
/// </summary>
public static partial class EmailHtml
{
    // Email clients have no CSS variables: the light values of --ink, --mute, --acc, --acc-ink and --on-acc (design-guide.md).
    private const string Ink = "#16201D";
    private const string Mute = "#56655F";
    private const string Accent = "#2C7A6A";
    private const string AccentInk = "#246859";
    private const string OnAccent = "#FFFFFF";

    /// <param name="body">The plain-text body.</param>
    /// <param name="ownSites">
    /// Kupro's own addresses. Only links to them get a text: a body can quote what a person wrote, and a link of theirs
    /// must show where it goes.
    /// </param>
    public static string Render(string body, IReadOnlyCollection<Uri> ownSites)
    {
        var html = new StringBuilder();
        var footer = false;
        foreach (var paragraph in body.ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var text = new List<string>(); // encoded lines, not written yet
            var pending = ""; // the last of them, still plain: a link on the next line may take its last sentence
            void Flush()
            {
                if (pending.Length > 0)
                {
                    text.Add(WebUtility.HtmlEncode(pending));
                    pending = "";
                }

                if (text.Count > 0)
                {
                    html.Append(CultureInfo.InvariantCulture, $"""<p style="margin:0 0 16px;{(footer ? $"font-size:13px;color:{Mute}" : "")}">{string.Join("<br>", text)}</p>""").Append('\n');
                    text.Clear();
                }
            }

            foreach (var line in paragraph.Split('\n'))
            {
                var match = LinkAtEnd().Match(line);
                if (!match.Success || !IsOwn(match.Groups["url"].Value, ownSites))
                {
                    if (pending.Length > 0)
                    {
                        text.Add(WebUtility.HtmlEncode(pending));
                    }

                    pending = line;
                    continue;
                }

                var url = WebUtility.HtmlEncode(match.Groups["url"].Value);
                var before = match.Groups["before"].Value.TrimEnd();
                var alone = before.Length == 0;
                var (rest, label) = SplitLabel(alone ? pending : before);
                if (alone || (rest.Length == 0 && text.Count == 0 && pending.Length == 0))
                {
                    pending = alone ? rest : "";
                    Flush();
                    html.Append(CultureInfo.InvariantCulture, $"""<table role="presentation" cellpadding="0" cellspacing="0" style="margin:0 0 16px"><tr><td bgcolor="{Accent}" style="border-radius:6px"><a href="{url}" style="display:inline-block;padding:10px 18px;color:{OnAccent};font-weight:600;text-decoration:none">{WebUtility.HtmlEncode(label)}</a></td></tr></table>""").Append('\n');
                    continue;
                }

                if (pending.Length > 0)
                {
                    text.Add(WebUtility.HtmlEncode(pending));
                    pending = "";
                }

                footer = true;
                text.Add($"""{WebUtility.HtmlEncode(rest)} <a href="{url}" style="color:{AccentInk}">{WebUtility.HtmlEncode(label)}</a>""".TrimStart());
            }

            Flush();
        }

        return $"""
            <!DOCTYPE html>
            <html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"></head>
            <body style="margin:0;padding:24px;font-family:system-ui,'Segoe UI',Arial,sans-serif;font-size:16px;line-height:1.5;color:{Ink}">
            <div style="max-width:560px">
            {html}</div>
            </body></html>
            """;
    }

    /// <summary>"Want that? Confirm here:" → "Want that?" and "Confirm here". Text without a colon stays whole.</summary>
    private static (string Before, string Label) SplitLabel(string text)
    {
        if (!text.EndsWith(':'))
        {
            return (text, "Kupro");
        }

        var start = SentenceEnd().Matches(text) is { Count: > 0 } ends ? ends[^1].Index + 1 : 0;
        return (text[..start].Trim(), text[start..^1].Trim());
    }

    private static bool IsOwn(string url, IReadOnlyCollection<Uri> ownSites) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.UserInfo.Length == 0
        && ownSites.Any(s => s.Scheme == uri.Scheme && s.Authority == uri.Authority);

    [GeneratedRegex(@"^(?<before>.*?)(?<=^|\s)(?<url>https?://\S+)$")]
    private static partial Regex LinkAtEnd();

    [GeneratedRegex(@"[.?!]\s")]
    private static partial Regex SentenceEnd();
}
