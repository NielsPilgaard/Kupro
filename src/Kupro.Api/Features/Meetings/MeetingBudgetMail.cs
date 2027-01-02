using System.Globalization;
using Kupro.Api.Features.Email;

namespace Kupro.Api.Features.Meetings;

/// <summary>The warnings that the month's meeting hours are 80 % used or used up, EN and DA.</summary>
/// <param name="Hours">The month's hours, granted ones included.</param>
/// <param name="CanAsk">Kupro's private beta: people can ask for more hours.</param>
/// <param name="SettingsUrl">From <see cref="EmailLink.AiSettings"/>; null: the email says where to look.</param>
public sealed record MeetingBudgetMail(string Workspace, bool Full, double Hours, DateOnly Reset, bool CanAsk, string? SettingsUrl)
{
    /// <param name="guest">A guest with billing access: the AI settings are closed to them, so no link.</param>
    public EmailMessage To(string to, string locale, bool guest)
    {
        var danish = locale.StartsWith("da", StringComparison.OrdinalIgnoreCase);
        var culture = CultureInfo.GetCultureInfo(danish ? "da-DK" : "en-GB");
        var hours = Hours.ToString("0.#", culture);
        var on = Reset.ToString(danish ? "d. MMMM" : "d MMMM", culture);
        var (subject, body) = (danish, Full) switch
        {
            (true, true) => ($"Mødetimerne i {Workspace} er brugt op",
                $"Alle {hours} mødetimer er brugt denne måned. Mikrofonen er slået fra indtil {on}. Tekst, der sendes via API, CLI eller MCP, bliver stadig til forslag, men med en enklere søgning på nøgleord."),
            (true, false) => ($"80 % af mødetimerne i {Workspace} er brugt",
                $"I har brugt 80 % af de {hours} mødetimer i denne måned. Når de er brugt op, er mikrofonen slået fra indtil {on}."),
            (false, true) => ($"The meeting hours in {Workspace} are used up",
                $"All {hours} meeting hours are used this month. The microphone is off until {on}. Text sent through the API, CLI or MCP still turns into proposals with a simpler keyword matcher."),
            (false, false) => ($"80% of the meeting hours in {Workspace} are used",
                $"80% of this month's {hours} meeting hours are used. When they run out, the microphone stops until {on}."),
        };
        return new EmailMessage(to, subject, $"{body}\n\n{(guest ? AskOwner(danish) : Next(danish))}");
    }

    private static string AskOwner(bool danish) => danish ? "Har I brug for flere timer, så spørg en ejer af arbejdsområdet." : "If you need more hours, ask an Owner of the workspace.";

    private string Next(bool danish)
    {
        var options = (danish, CanAsk) switch
        {
            (true, true) => "Har I brug for flere, kan I bede Kupro om dem eller bruge jeres egen AI-nøgle uden timegrænse.",
            (true, false) => "Har I brug for flere, kan I bruge jeres egen AI-nøgle uden timegrænse.",
            (false, true) => "If you need more, ask Kupro for them, or use your own AI key with no hour limit.",
            (false, false) => "If you need more, use your own AI key with no hour limit.",
        };
        return (danish, SettingsUrl) switch
        {
            (true, null) => $"{options} Det gør I under Indstillinger → AI.",
            (false, null) => $"{options} You do that under Settings → AI.",
            (true, _) => $"{options}\n\nFå flere timer:\n{SettingsUrl}",
            (false, _) => $"{options}\n\nGet more hours:\n{SettingsUrl}",
        };
    }
}
