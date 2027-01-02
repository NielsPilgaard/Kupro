using Kupro.Api.Features.Email;

namespace Kupro.Api.Features.Workspaces;

/// <summary>The invite to a workspace, EN and DA.</summary>
public static class InviteMail
{
    /// <param name="inviter">Who invited them; null when an import did.</param>
    /// <param name="appUrl"><c>Api:PublicUrl</c>. Unset: no link, only how to accept.</param>
    /// <param name="memberId">Opens the invite in the app. Not a secret: accepting needs the invited address, verified.</param>
    public static EmailMessage For(string to, string locale, string workspace, string? inviter, string? appUrl, Guid memberId)
    {
        workspace = OneLine(workspace);
        inviter = inviter is null ? null : OneLine(inviter);
        var danish = locale.StartsWith("da", StringComparison.OrdinalIgnoreCase);
        var link = string.IsNullOrEmpty(appUrl) ? null : $"{appUrl.TrimEnd('/')}/?invite={memberId}";
        return danish
            ? new EmailMessage(to, $"Du er inviteret til {workspace} i Kupro", $"""
                Hej

                {(inviter is null ? $"Du er inviteret til {workspace} i Kupro" : $"{inviter} har inviteret dig til {workspace} i Kupro")}, hvor teamet planlægger sit arbejde.

                {(link is null ? "Log ind i Kupro for at deltage." : $"Åbn invitationen:\n{link}")}

                Log ind, eller opret en konto, med {to}. Invitationen gælder kun den adresse.

                Venter du ikke denne mail, kan du se bort fra den.
                """)
            : new EmailMessage(to, $"You're invited to {workspace} on Kupro", $"""
                Hi,

                {(inviter is null ? $"You're invited to {workspace} on Kupro" : $"{inviter} invited you to {workspace} on Kupro")}, where the team plans its work.

                {(link is null ? "Sign in to Kupro to join." : $"Open the invite:\n{link}")}

                Sign in, or create an account, with {to}. The invite only works for that address.

                Not expecting this? You can ignore this email.
                """);
    }

    /// <summary>Names are free text and the mail goes to any address: a line break in one could forge a paragraph of ours.</summary>
    private static string OneLine(string name) =>
        string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
