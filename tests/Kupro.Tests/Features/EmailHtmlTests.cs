using Kupro.Api.Features.Email;

namespace Kupro.Tests.Features;

/// <summary>The HTML part made from an email's plain text: no long link in sight, and no hidden link of someone else's.</summary>
public sealed class EmailHtmlTests
{
    private const string App = "https://app.kupro.test";

    private static string Render(string body) => EmailHtml.Render(body, [new Uri(App)]);

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void A_link_on_its_own_line_is_a_button_named_by_the_sentence_before(string newline)
    {
        var html = Render($"Hi,\n\nDo you want that? Confirm here:\n{App}/confirm?a=1&b=2\n\nBye".ReplaceLineEndings(newline));

        html.ShouldContain(">Do you want that?</p>");
        html.ShouldContain($"<a href=\"{App}/confirm?a=1&amp;b=2\"");
        html.ShouldContain("font-weight:600;text-decoration:none\">Confirm here</a>");
        html.ShouldNotContain(">https://");
    }

    [Fact]
    public void A_link_that_is_the_whole_paragraph_is_a_button() =>
        Render($"Open WEB-1 in Kupro: {App}/w/acme").ShouldContain("text-decoration:none\">Open WEB-1 in Kupro</a>");

    [Fact]
    public void A_link_after_other_text_is_a_small_footer_link()
    {
        var html = Render($"Hi\n\nSent by Kupro for example.com. Stop these emails: {App}/stop?token=x");

        html.ShouldContain("font-size:13px");
        html.ShouldContain("Sent by Kupro for example.com. <a href=");
        html.ShouldContain(">Stop these emails</a>");
    }

    [Theory]
    [InlineData("Confirm here:\nhttps://evil.test/x")]
    [InlineData("Confirm here: https://evil.test/x")]
    [InlineData("Confirm here: https://app.kupro.test@evil.test/x")]
    [InlineData("Confirm here: https://app.kupro.test.evil.test/x")]
    public void A_link_to_anywhere_else_stays_visible_text(string body)
    {
        var html = Render(body);

        html.ShouldNotContain("<a ");
        html.ShouldContain("evil.test/x");
    }

    [Fact]
    public void Text_is_encoded_and_lines_are_kept()
    {
        var html = Render("- WEB-1: “<b>x</b>”\n- WEB-2");

        html.ShouldContain("&lt;b&gt;x&lt;/b&gt;");
        html.ShouldContain("<br>- WEB-2");
        html.ShouldNotContain("<b>");
    }
}
