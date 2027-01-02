using Kupro.Api.Features.Ai;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Meetings;

namespace Kupro.Tests.Features;

/// <summary>The AI usage and key warnings: a button to the AI settings, except for guests, who can't open them.</summary>
public sealed class AiMailTests
{
    private const string App = "https://app.kupro.test";
    private static readonly string Settings = EmailLink.AiSettings(App + "/", "acme")!;

    private static MeetingBudgetMail Budget(bool full, bool canAsk, string? url) => new("Acme", full, 12.5, new DateOnly(2027, 2, 1), canAsk, url);

    private static string Html(EmailMessage mail) => System.Net.WebUtility.HtmlDecode(EmailHtml.Render(mail.Body, [new Uri(App)]));

    [Fact]
    public void The_usage_warning_offers_what_the_server_allows()
    {
        var beta = Budget(full: true, canAsk: true, Settings).To("a@acme.dk", "da", guest: false);

        beta.Body.ShouldStartWith("Alle 12,5 mødetimer er brugt denne måned. Mikrofonen er slået fra indtil 1. februar.");
        beta.Body.ShouldContain("bede Kupro om dem");
        Html(beta).ShouldContain($"<a href=\"{App}/w/acme/settings/ai\"");
        Html(beta).ShouldContain(">Få flere timer</a>");
        Budget(full: false, canAsk: false, Settings).To("a@acme.dk", "en", guest: false).Body.ShouldNotContain("ask Kupro");
    }

    [Theory]
    [InlineData("da", "Udskift nøglen")]
    [InlineData("en", "Replace the key")]
    public void The_key_warning_has_a_button_to_replace_it(string locale, string button)
    {
        var mail = new AiKeyMail("Acme", "Scaleway", "401 Unauthorized", Settings).To("a@acme.dk", locale, guest: false);

        mail.Body.ShouldContain("(401 Unauthorized)");
        Html(mail).ShouldContain($"text-decoration:none\">{button}</a>");
    }

    [Theory]
    [InlineData("da", "ejer af arbejdsområdet")]
    [InlineData("en", "an Owner of the workspace")]
    public void A_guest_is_told_whom_to_ask(string locale, string ask)
    {
        EmailMessage[] mails = [Budget(true, true, Settings).To("g@acme.dk", locale, guest: true), new AiKeyMail("Acme", "Scaleway", "401", Settings).To("g@acme.dk", locale, guest: true)];

        mails.ShouldAllBe(m => m.Body.Contains(ask, StringComparison.Ordinal) && !m.Body.Contains("https://", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_a_public_address_the_emails_say_where_to_look()
    {
        EmailMessage[] mails = [Budget(true, true, null).To("a@acme.dk", "en", guest: false), new AiKeyMail("Acme", "Scaleway", "401", null).To("a@acme.dk", "en", guest: false)];

        mails.ShouldAllBe(m => m.Body.Contains("Settings → AI", StringComparison.Ordinal));
    }
}
