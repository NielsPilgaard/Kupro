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
