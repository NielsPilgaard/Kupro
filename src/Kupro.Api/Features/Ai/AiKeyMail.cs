using Kupro.Api.Features.Email;

namespace Kupro.Api.Features.Ai;

/// <summary>The warning that a vendor refused the workspace's own AI key, EN and DA.</summary>
/// <param name="Connection">The connection's name, e.g. Scaleway.</param>
/// <param name="Error">What the vendor answered.</param>
/// <param name="SettingsUrl">From <see cref="EmailLink.AiSettings"/>; null: the email says where to look.</param>
public sealed record AiKeyMail(string Workspace, string Connection, string Error, string? SettingsUrl)
{
    /// <param name="guest">A guest with billing access: the AI settings are closed to them, so no link.</param>
    public EmailMessage To(string to, string locale, bool guest) => locale.StartsWith("da", StringComparison.OrdinalIgnoreCase)
        ? new EmailMessage(to, $"{Connection} afviste nøglen i {Workspace}", $"""
            {Connection} afviste arbejdsområdets nøgle ({Error}).

            Mikrofonen er slået fra, og skrevet tekst tolkes kun ud fra nøgleord. Kupro skifter ikke til sin egen nøgle.

            {(guest ? "Bed en ejer af arbejdsområdet om at udskifte nøglen eller fjerne forbindelsen. Uden den bruger I igen de inkluderede timer."
                : $"Udskift nøglen{(SettingsUrl is null ? " under Indstillinger → AI" : "")}, eller fjern forbindelsen for at gå tilbage til de inkluderede timer.")}{(guest || SettingsUrl is null ? "" : $"\n\nUdskift nøglen:\n{SettingsUrl}")}
            """)
        : new EmailMessage(to, $"{Connection} rejected the key in {Workspace}", $"""
            {Connection} rejected the workspace's key ({Error}).

            The microphone is off, and typed text turns into proposals with a simpler keyword matcher. Kupro doesn't switch to its own key.

            {(guest ? "Ask an Owner of the workspace to replace the key or remove the connection. Without it you are back on the included hours."
                : $"Replace the key{(SettingsUrl is null ? " in Settings → AI" : "")}, or remove the connection to go back to the included hours.")}{(guest || SettingsUrl is null ? "" : $"\n\nReplace the key:\n{SettingsUrl}")}
            """);
}
