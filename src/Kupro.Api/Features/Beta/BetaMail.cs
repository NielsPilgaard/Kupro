using System.Security.Cryptography;
using System.Text;
using Kupro.Api.Features.Email;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace Kupro.Api.Features.Beta;

/// <summary>Single-use link tokens: a random secret goes in the link, only its SHA-256 is stored.</summary>
internal static class BetaTokens
{
    public static string New() => Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// The waitlist and invite emails, in the language of the page the person signed up on (ADR-011). Links to the
/// confirm and remove steps go to the beta page on the site, which posts them: mail scanners open GET links.
/// </summary>
public sealed class BetaMail(IOptions<BetaOptions> options, IConfiguration configuration, IDataProtectionProvider protection)
{
    /// <summary>Removal links work for as long as Data Protection keeps its keys; they carry the email, encrypted.</summary>
    private readonly IDataProtector _removal = protection.CreateProtector("Kupro.Beta.Removal");

    public const int InviteDays = 30;

    /// <summary>The email a removal token was made for; null when the token is not ours or was tampered with.</summary>
    public string? RemovalEmail(string token)
    {
        try
        {
            return _removal.Unprotect(token);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public EmailMessage Confirm(string to, string language, string token)
    {
        var confirm = SiteLink(language, "confirm", token);
        var remove = SiteLink(language, "remove", _removal.Protect(to));
        return Danish(language)
            ? new EmailMessage(to, "Bekræft din plads i Kupros lukkede beta", $"""
                Hej

                Tak, fordi du har skrevet dig op til Kupros lukkede beta. Bekræft, at det var dig:
                {confirm}

                Indtil du gør det, står du ikke på listen, og vi sletter anmodningen efter 7 dage.

                Vi lukker teams ind i hold. Når det er din tur, får du en invitation med et link til at oprette dit arbejdsområde. Betaen er gratis, og når de betalte planer åbner, forbliver beta-arbejdsområder gratis, indtil vi giver dig besked.

                Niels, Kupro

                Du får denne mail, fordi nogen skrev adressen på Kupros betaside. Fjern mig fra listen: {remove}
                """, FromMailbox: true)
            : new EmailMessage(to, "Confirm your place in the Kupro beta", $"""
                Hi,

                Thanks for joining the waitlist for Kupro's private beta. Confirm it was you:
                {confirm}

                Until you do, you're not on the list, and we delete the request after 7 days.

                We let teams in by batch. When it's your turn, you'll get an invite with a link to create your workspace. The beta is free, and when paid plans open, beta workspaces stay free until we give you notice.

                Niels, Kupro

                You get this because someone entered this address on Kupro's beta page. Remove me from the list: {remove}
                """, FromMailbox: true);
    }

    public EmailMessage Invite(string to, string language, string token)
    {
        var link = $"{AppUrl}/beta/invite?token={Uri.EscapeDataString(token)}";
        var remove = SiteLink(language, "remove", _removal.Protect(to));
        return Danish(language)
            ? new EmailMessage(to, "Din plads i Kupros beta er klar", $"""
                Hej

                Der er plads til dit team i Kupros lukkede beta. Opret dit arbejdsområde her:
                {link}

                Linket virker én gang og i {InviteDays} dage. Log ind eller opret en konto med den mailadresse, du vil bruge; invitationen følger kontoen, der åbner linket.

                Betaen er gratis med alle funktioner, mødeagenten inklusive. Når de betalte planer åbner, forbliver dit arbejdsområde gratis, indtil vi giver dig besked.

                Niels, Kupro

                Vil du ikke have pladsen? Fjern mig: {remove}
                """, FromMailbox: true)
            : new EmailMessage(to, "Your place in the Kupro beta is ready", $"""
                Hi,

                There's a place for your team in Kupro's private beta. Create your workspace here:
                {link}

                The link works once and for {InviteDays} days. Sign in, or create an account with the email you want to use; the invite goes to the account that opens the link.

                The beta is free with every feature, the meeting agent included. When paid plans open, your workspace stays free until we give you notice.

                Niels, Kupro

                Don't want the place? Remove me: {remove}
                """, FromMailbox: true);
    }

    private static bool Danish(string language) => language == "da";

    private string AppUrl => configuration["Api:PublicUrl"]?.TrimEnd('/') ?? "";

    /// <summary>The site's beta page in the person's language: <c>/beta</c> or <c>/da/beta</c>.</summary>
    private string SiteLink(string language, string step, string token) =>
        $"{(options.Value.SiteUrl is { Length: > 0 } site ? site.TrimEnd('/') : AppUrl)}{(Danish(language) ? "/da" : "")}/beta?{step}={Uri.EscapeDataString(token)}";
}
