using Kupro.Api.Features.Email;
using Kupro.Api.Features.Imports;
using Kupro.Import.Snapshot;

namespace Kupro.Tests.Features;

/// <summary>The import's emails: in the owner's language, and with a button to the next step.</summary>
public sealed class ImportMailTests
{
    private const string App = "https://app.kupro.test";
    private static readonly Guid Import = Guid.Parse("0197a000-0000-7000-8000-000000000001");
    private static readonly string ImportUrl = $"{App}/w/acme/imports/{Import}";

    private static ImportMail Mail(string locale, string source = SourceKinds.Jira, string? app = App + "/") =>
        new("owner@acme.example", locale, "Acme", source, EmailLink.Workspace(app, "acme"), Import);

    private static string Html(EmailMessage mail) => EmailHtml.Render(mail.Body, [new Uri(App)]);

    private static string Button(string url, string label) =>
        $"<a href=\"{url}\" style=\"display:inline-block;padding:10px 18px;color:#FFFFFF;font-weight:600;text-decoration:none\">{label}</a>";

    [Fact]
    public void A_finished_import_says_what_came_and_opens_the_workspace()
    {
        var mail = Mail("da-DK", SourceKinds.Snapshot).Done(new ImportRunCounts { Issues = 10500, Projects = 1, Attachments = 2000 }, toInvite: true);

        mail.Subject.ShouldBe("Importen fra et snapshot til Acme er færdig");
        mail.Body.ShouldContain("10.500 opgaver ligger nu i Acme.");
        mail.Body.ShouldContain("- 1 projekt\n- 2.000 vedhæftede filer");
        mail.Body.ShouldNotContain("sprint");
        mail.Body.ShouldNotContain("kunne ikke hentes");
        var html = System.Net.WebUtility.HtmlDecode(Html(mail));
        html.ShouldContain(Button($"{App}/w/acme", "Åbn arbejdsområdet"));
        html.ShouldContain($"<a href=\"{ImportUrl}?tab=people\"");
        html.ShouldContain(">Se rapporten</a>");
    }

    [Fact]
    public void A_finished_import_in_english_leaves_out_what_there_is_none_of()
    {
        var mail = Mail("en").Done(new ImportRunCounts { Issues = 1, AttachmentsMissing = 2 }, toInvite: false);

        mail.Subject.ShouldBe("Your import from Jira into Acme is done");
        mail.Body.ShouldStartWith("1 issue is now in Acme.\n\n2 files could not be fetched.");
        mail.Body.ShouldNotContain("tab=people");
        Html(mail).ShouldContain(Button($"{App}/w/acme", "Open the workspace"));
    }

    [Theory]
    [InlineData("da", "Importen fra Jira til Acme stoppede", "Åbn importen")]
    [InlineData("en-GB", "Your import from Jira into Acme stopped", "Open the import")]
    public void A_stopped_import_says_why_and_opens_the_import(string locale, string subject, string button)
    {
        var mail = Mail(locale).Stopped("Token rejected.");

        mail.Subject.ShouldBe(subject);
        mail.Body.ShouldStartWith("Token rejected.\n\n");
        System.Net.WebUtility.HtmlDecode(Html(mail)).ShouldContain(Button(ImportUrl, button));
    }

    [Fact]
    public void Without_a_public_address_the_emails_say_where_to_look()
    {
        EmailMessage[] mails = [Mail("en", app: "").Done(new ImportRunCounts { Issues = 2 }, toInvite: true), Mail("en", app: null).Stopped("No."), Mail("en", app: null).SyncOff()];

        mails.ShouldAllBe(m => m.Body.Contains("under Settings → Import in Kupro", StringComparison.Ordinal) && !m.Body.Contains("/imports/", StringComparison.Ordinal));
    }
}
