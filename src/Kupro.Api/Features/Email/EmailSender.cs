using Kupro.Api.Features.Outbox;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Kupro.Api.Features.Email;

/// <param name="FromMailbox">
/// Written by a person, who wants the answer: it comes from the mailbox people read (<see cref="EmailOptions.ReplyTo"/>).
/// Everything else comes from <see cref="EmailOptions.From"/> and asks for no reply.
/// </param>
public sealed record EmailMessage(string To, string Subject, string Body, bool FromMailbox = false);

/// <summary>Outgoing email. Interface because the transport is an external system (vendor: ADR-006).</summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct);
}

/// <summary>
/// Configuration section <c>Email</c>. With a <see cref="Host"/>, mail goes out over SMTP: Scaleway Transactional Email
/// in production (ADR-006), Mailpit locally and in E2E. Without one, emails are only logged.
/// </summary>
public sealed class EmailOptions
{
    public const string Section = "Email";

    public string? Host { get; set; }
    public int Port { get; set; } = 587;

    /// <summary>Upgrade the connection with STARTTLS, and refuse to send without it. Off only for Mailpit.</summary>
    public bool StartTls { get; set; } = true;

    /// <summary>Empty: no authentication (Mailpit).</summary>
    public string? User { get; set; }

    public string? Password { get; set; }

    /// <summary>Sender of automatic emails, e.g. <c>Kupro &lt;no-reply@kupro.dk&gt;</c>. Its domain must be verified with the vendor.</summary>
    public string From { get; set; } = "Kupro <no-reply@kupro.local>";

    /// <summary>
    /// The mailbox people read, e.g. <c>support@kupro.dk</c>: the sender of the emails a person signs
    /// (<see cref="EmailMessage.FromMailbox"/>). On another domain than <see cref="From"/> it is only their Reply-To, as
    /// the vendor refuses a sender it hasn't verified. Optional.
    /// </summary>
    public string? ReplyTo { get; set; }

    public bool Enabled => !string.IsNullOrWhiteSpace(Host);
}

/// <summary>Logs instead of sending, when no SMTP host is configured (self-hosted without mail, tests).</summary>
public sealed partial class LoggingEmailSender(ILogger<LoggingEmailSender> logger) : IEmailSender
{
    public Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        LogEmail(logger, message.To, message.Subject, message.Body);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Email to {To}: {Subject} | {Body}")]
    private static partial void LogEmail(ILogger logger, string to, string subject, string body);
}

/// <summary>
/// Sends mail over SMTP as plain text and HTML (<see cref="EmailHtml"/>), one connection per message: Kupro sends a handful at a time (invites, exports,
/// warnings). Failures throw; callers decide whether the action still stands. Bodies hold single-use links, so they
/// are never logged here.
/// </summary>
public sealed partial class SmtpEmailSender(IOptions<EmailOptions> options, IConfiguration configuration, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    /// <summary>The app and the site: the only addresses our own links go to.</summary>
    private readonly Uri[] _ownSites =
    [
        .. new[] { configuration["Api:PublicUrl"], configuration["Beta:SiteUrl"] }
            .Select(url => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri : null).OfType<Uri>(),
    ];

    public async Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        var o = options.Value;
        var mime = new MimeMessage();
        var from = MailboxAddress.Parse(o.From);
        if (message.FromMailbox && !string.IsNullOrWhiteSpace(o.ReplyTo))
        {
            var mailbox = MailboxAddress.Parse(o.ReplyTo);
            if (string.Equals(mailbox.Domain, from.Domain, StringComparison.OrdinalIgnoreCase))
            {
                from = new MailboxAddress(from.Name, mailbox.Address);
            }
            else
            {
                mime.ReplyTo.Add(mailbox);
            }
        }

        mime.From.Add(from);

        mime.To.Add(MailboxAddress.Parse(message.To));
        mime.Subject = message.Subject;
        mime.Body = new BodyBuilder { TextBody = message.Body, HtmlBody = EmailHtml.Render(message.Body, _ownSites) }.ToMessageBody();

        using var smtp = new SmtpClient();
        await smtp.ConnectAsync(o.Host!, o.Port, o.StartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.None, ct);
        if (!string.IsNullOrEmpty(o.User))
        {
            await smtp.AuthenticateAsync(o.User, o.Password ?? "", ct);
        }

        await smtp.SendAsync(new SendRequest(mime), ct);
        await smtp.DisconnectAsync(quit: true, ct);
        LogSent(logger, message.Subject);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Email sent: {Subject}")]
    private static partial void LogSent(ILogger logger, string subject);
}

public static class EmailSetup
{
    /// <summary>SMTP when <c>Email:Host</c> is set, otherwise the logging sender. Emails go through the outbox either way.</summary>
    public static IHostApplicationBuilder AddKuproEmail(this IHostApplicationBuilder builder)
    {
        var section = builder.Configuration.GetSection(EmailOptions.Section);
        builder.Services.Configure<EmailOptions>(section);
        if ((section.Get<EmailOptions>() ?? new EmailOptions()).Enabled)
        {
            builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
        }
        else
        {
            builder.Services.AddSingleton<IEmailSender, LoggingEmailSender>();
        }

        // Every email goes through the outbox (ADR-025); only its handler calls the sender.
        builder.Services.AddScoped<EmailOutbox>();
        builder.Services.AddSingleton<IOutboxHandler, EmailOutboxHandler>();
        return builder;
    }
}
