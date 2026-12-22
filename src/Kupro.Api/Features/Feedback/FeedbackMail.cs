using System.Globalization;
using System.Security.Cryptography;
using Kupro.Api.Features.Email;
using Microsoft.AspNetCore.DataProtection;

namespace Kupro.Api.Features.Feedback;

/// <summary>What a status email says about one report.</summary>
/// <param name="Reference">The issue key the reporter was given.</param>
/// <param name="Site">The site it was sent from, e.g. <c>example.com</c>.</param>
/// <param name="Quote">The reporter's first line; only when Kupro knows the reporter wrote it.</param>
public sealed record FeedbackNews(string Reference, string Site, string? Quote, DateTimeOffset SentAt);

/// <summary>
/// The emails to a reporter (task 047 §3), in the language of the page they reported on. An email to a claimed address
/// holds no text from the report: anyone can send one in someone else's name, and Kupro must not carry their words.
/// The links open a page with a button, as mail scanners open links.
/// </summary>
public sealed class FeedbackMail(IConfiguration configuration, IDataProtectionProvider protection)
{
    /// <summary>Stop links carry the contact's id, encrypted: every email has one, and they keep working.</summary>
    private readonly IDataProtector _stop = protection.CreateProtector("Kupro.Feedback.Stop");

    /// <summary>The same for a site's notification list (task 079), with its own purpose so neither link opens the other.</summary>
    private readonly IDataProtector _notifyStop = protection.CreateProtector("Kupro.Feedback.NotifyStop");

    /// <summary>False without a public address, as a self-hosted Kupro may be: the links would lead nowhere, so no email goes out.</summary>
    public bool CanLink => !string.IsNullOrEmpty(configuration["Api:PublicUrl"]);

    /// <summary>The contact a stop link was made for; null when the token isn't ours.</summary>
    public Guid? StoppedContact(string token)
    {
        try
        {
            return Guid.Parse(_stop.Unprotect(token), CultureInfo.InvariantCulture);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>The notification target a stop link was made for; null when the token isn't one.</summary>
    public Guid? StoppedTarget(string token)
    {
        if (!token.StartsWith(FeedbackNotifications.TokenPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            return Guid.Parse(_notifyStop.Unprotect(token[FeedbackNotifications.TokenPrefix.Length..]), CultureInfo.InvariantCulture);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>A page of the web app, e.g. an issue: <c>/w/acme/p/WEB?issue=WEB-1</c>.</summary>
    public string AppLink(string path) => $"{configuration["Api:PublicUrl"]?.TrimEnd('/')}{path}";

    /// <summary>Asks an address an Owner typed whether it wants to hear about a site's reports (task 079).</summary>
    public EmailMessage NotifyConfirm(FeedbackNotifyTarget to, FeedbackNotifySite site, string owner, string token)
    {
        var confirm = Link("confirm", token);
        return to.Language == "da"
            ? new EmailMessage(to.Address, $"Bekræft mails om meldinger fra {site.Site}", $"""
                Hej

                {owner}, der er ejer af {site.Workspace} i Kupro, vil gerne have, at denne adresse får en mail, når nogen melder et problem på {site.Site}.

                Vil du det? Bekræft her:
                {confirm}

                Linket virker i {FeedbackUpdates.ConfirmWindow.Days} dage. Venter du ikke denne mail, så se bort fra den. Så sender vi ikke mere.

                Sendt af Kupro for {site.Workspace}. Du får den, fordi en ejer har skrevet adressen. Sig nej tak til flere: {NotifyStopLink(to)}
                """)
            : new EmailMessage(to.Address, $"Confirm emails about feedback on {site.Site}", $"""
                Hi,

                {owner}, an Owner of {site.Workspace} in Kupro, would like this address to get an email when someone reports a problem on {site.Site}.

                Do you want that? Confirm here:
                {confirm}

                The link works for {FeedbackUpdates.ConfirmWindow.Days} days. Not expecting this? Ignore it, and nothing more is sent.

                Sent by Kupro for {site.Workspace}. You get this because an Owner typed this address. Say no to any more: {NotifyStopLink(to)}
                """);
    }

    /// <summary>One new report (task 079 D5): the site, the reference, a link and the first line, redacted and plain.</summary>
    public EmailMessage NotifyReport(FeedbackNotifyTarget to, FeedbackNotifySite site, FeedbackNotifyItem report, string link)
    {
        var danish = to.Language == "da";
        var quote = report.Quote is null ? "" : $"\n“{report.Quote}”\n";
        return new EmailMessage(to.Address, danish ? $"Ny melding på {site.Site}: {report.Reference}" : $"New report on {site.Site}: {report.Reference}", $"""
            {(danish ? "Hej" : "Hi,")}

            {(danish ? $"Nogen har meldt et problem på {site.Site}. Det ligger i Kupro som {report.Reference}." : $"Someone reported a problem on {site.Site}. It is in Kupro as {report.Reference}.")}
            {quote}
            {(danish ? $"Åbn {report.Reference} i Kupro" : $"Open {report.Reference} in Kupro")}: {link}

            {Footer(to, site, danish)}
            """);
    }

    /// <summary>
    /// Several reports at once: the rest of an hour past the limit, or a day's. Lists the first
    /// <see cref="FeedbackNotifications.ListedInBatch"/>; <paramref name="total"/> counts them all.
    /// </summary>
    public EmailMessage NotifyBatch(FeedbackNotifyTarget to, FeedbackNotifySite site, bool daily, IReadOnlyList<FeedbackNotifyItem> reports, int total, string link)
    {
        var danish = to.Language == "da";
        var subject = (daily, danish) switch
        {
            (true, true) => $"{total} {(total == 1 ? "ny melding" : "nye meldinger")} på {site.Site}",
            (true, false) => $"{total} new report{(total == 1 ? "" : "s")} on {site.Site}",
            (false, true) => $"{total} {(total == 1 ? "melding" : "meldinger")} mere på {site.Site} den sidste time",
            (false, false) => $"{total} more report{(total == 1 ? "" : "s")} on {site.Site} in the last hour",
        };
        var lead = (daily, danish) switch
        {
            (true, true) => $"Det seneste døgn har nogen meldt {total} problem{(total == 1 ? "" : "er")} på {site.Site}:",
            (true, false) => $"In the last day, people reported {total} problem{(total == 1 ? "" : "s")} on {site.Site}:",
            (false, true) => $"Der kom så mange på en time, at resten samles her. {total} mere på {site.Site}:",
            (false, false) => $"So many came in one hour that the rest are gathered here. {total} more on {site.Site}:",
        };
        var lines = string.Join("\n", reports.Select(r => r.Quote is null ? $"- {r.Reference}" : $"- {r.Reference}: “{r.Quote}”"));
        var more = total > reports.Count ? (danish ? $"\n… og {total - reports.Count} mere." : $"\n… and {total - reports.Count} more.") : "";
        return new EmailMessage(to.Address, subject, $"""
            {(danish ? "Hej" : "Hi,")}

            {lead}

            {lines}{more}

            {(danish ? "Se dem i Kupro" : "See them in Kupro")}: {link}

            {Footer(to, site, danish)}
            """);
    }

    private string Footer(FeedbackNotifyTarget to, FeedbackNotifySite site, bool danish) => danish
        ? $"Sendt af Kupro. En ejer af {site.Workspace} har tilføjet denne adresse. Stop disse mails: {NotifyStopLink(to)}"
        : $"Sent by Kupro. An Owner of {site.Workspace} added this address. Stop these emails: {NotifyStopLink(to)}";

    private string NotifyStopLink(FeedbackNotifyTarget to) =>
        Link("stop", FeedbackNotifications.TokenPrefix + _notifyStop.Protect(to.Id.ToString()));

    public EmailMessage Confirm(FeedbackContact to, FeedbackNews news, string token)
    {
        var confirm = Link("confirm", token);
        return to.Language == "da"
            ? new EmailMessage(to.Email, $"Vil du høre nyt om din feedback til {news.Site}?", $"""
                Hej

                {news.Site} har modtaget feedback fra dig. Referencen er {news.Reference}.

                Vil du have en mail, når der sker noget med den? Bekræft din adresse:
                {confirm}

                Linket virker i {FeedbackUpdates.ConfirmWindow.Days} dage. Bekræfter du ikke, skriver vi ikke mere om den.

                Var det ikke dig? Så har en anden skrevet din adresse. Du kan se bort fra mailen eller sige nej tak til flere: {StopLink(to)}

                Sendt af Kupro for {news.Site}
                """)
            : new EmailMessage(to.Email, $"Want news about your feedback to {news.Site}?", $"""
                Hi,

                {news.Site} has received feedback from you. The reference is {news.Reference}.

                Want an email when something happens with it? Confirm your address:
                {confirm}

                The link works for {FeedbackUpdates.ConfirmWindow.Days} days. If you don't confirm, we won't write about it again.

                Wasn't it you? Then someone else entered your address. You can ignore this email, or say no to any more: {StopLink(to)}

                Sent by Kupro for {news.Site}
                """);
    }

    public EmailMessage Status(FeedbackContact to, FeedbackNews news, FeedbackStage stage)
    {
        var danish = to.Language == "da";
        var (subject, line) = (stage, danish) switch
        {
            (FeedbackStage.Received, true) => ("Vi har fået din feedback", "Vi har fået din feedback og skriver, når der sker noget med den."),
            (FeedbackStage.Received, false) => ("We got your feedback", "We got your feedback, and we'll write when something happens with it."),
            (FeedbackStage.InProgress, true) => ("Vi arbejder på din feedback", "Nogen arbejder nu på det, du skrev om."),
            (FeedbackStage.InProgress, false) => ("We're working on your feedback", "Someone is now working on what you wrote about."),
            (FeedbackStage.Fixed, true) => ("Din feedback er løst", "Det, du skrev om, er løst. Tak, fordi du sagde det."),
            (FeedbackStage.Fixed, false) => ("Your feedback is fixed", "What you wrote about is fixed. Thank you for telling us."),
            (_, true) => ("Din feedback er lukket", "Vi har lukket din feedback uden at ændre noget. Tak, fordi du skrev."),
            (_, false) => ("Your feedback is closed", "We closed your feedback without making a change. Thank you for writing."),
        };
        var sent = danish
            ? news.SentAt.UtcDateTime.ToString("d. MMMM yyyy", CultureInfo.GetCultureInfo("da-DK"))
            : news.SentAt.UtcDateTime.ToString("d MMMM yyyy", CultureInfo.GetCultureInfo("en-GB"));
        var about = danish
            ? $"Reference: {news.Reference}, sendt fra {news.Site} den {sent}"
            : $"Reference: {news.Reference}, sent from {news.Site} on {sent}";
        var quote = news.Quote is null ? "" : danish ? $"\nDu skrev: “{news.Quote}”" : $"\nYou wrote: “{news.Quote}”";
        return new EmailMessage(to.Email, $"{subject} ({news.Reference})", $"""
            {(danish ? "Hej" : "Hi,")}

            {line}

            {about}{quote}

            {(danish ? $"Sendt af Kupro for {news.Site}. Stop mails om din feedback" : $"Sent by Kupro for {news.Site}. Stop emails about your feedback")}: {StopLink(to)}
            """);
    }

    private string StopLink(FeedbackContact to) => Link("stop", _stop.Protect(to.Id.ToString()));

    /// <summary>Not under <c>/feedback/</c>: the web server serves the widget's files there.</summary>
    private string Link(string step, string token) =>
        $"{configuration["Api:PublicUrl"]?.TrimEnd('/')}/feedback-emails/{step}?token={Uri.EscapeDataString(token)}";
}
