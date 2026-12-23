using System.Text.Encodings.Web;
using System.Text.Json;
using Kupro.Api.Data;
using Kupro.Api.Features.Outbox;
using MailKit.Net.Smtp;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Email;

/// <summary>The kind of each email Kupro sends: the label on its outbox row, metrics and logs.</summary>
public static class EmailKinds
{
    public const string WaitlistConfirm = "waitlist-confirm";
    public const string BetaInvite = "beta-invite";
    public const string MemberInvite = "member-invite";
    public const string AiBudgetWarning = "ai-budget-warning";
    public const string AiKeyRejected = "ai-key-rejected";
    public const string ImportDone = "import-done";
    public const string ImportSyncOff = "import-sync-off";
    public const string ExportReady = "export-ready";
    public const string HoursRequest = "hours-request";
    public const string HoursDecision = "hours-decision";
    public const string VoiceReportsWaiting = "voice-reports-waiting";
    public const string FeedbackConfirm = "feedback-confirm";
    public const string FeedbackStatus = "feedback-status";
    public const string FeedbackNotify = "feedback-notify";
    public const string FeedbackNotifyConfirm = "feedback-notify-confirm";
}

/// <summary>
/// Every email goes through the outbox (ADR-025): <see cref="Add"/> stages it in the caller's transaction,
/// <see cref="SendAsync"/> sends it after the commit. Scoped.
/// </summary>
public sealed class EmailOutbox(OutboxService outbox)
{
    public OutboxMessage Add(KuproDbContext db, EmailMessage message, string kind) =>
        outbox.Add(db, new OutboxItem(EmailOutboxHandler.Type, kind, message.To, message.Subject,
            JsonSerializer.Serialize(message, EmailOutboxHandler.Json)));

    /// <summary>
    /// Deletes every email of these kinds to <paramref name="to"/> that is waiting or given up, now: for a person who
    /// left, or a confirmation a newer one replaces. One being sent right now still goes.
    /// </summary>
    public static Task DropAsync(KuproDbContext db, string to, string[] kinds, CancellationToken ct) =>
        db.OutboxMessages.Where(m => m.Type == EmailOutboxHandler.Type && m.Target == to && kinds.Contains(m.Kind))
            .ExecuteDeleteAsync(ct);

    /// <summary>Deletes every email sent for this subscription (<see cref="OutboxMessage.AboutId"/>) that is waiting or given up.</summary>
    public static Task DropAboutAsync(KuproDbContext db, Guid about, CancellationToken ct) =>
        db.OutboxMessages.Where(m => m.AboutId == about).ExecuteDeleteAsync(ct);

    /// <inheritdoc cref="OutboxService.SendAsync"/>
    public Task SendAsync(IReadOnlyCollection<OutboxMessage> rows) => outbox.SendAsync(rows);
}

/// <summary>Sends an outbox row of type <c>email</c> through <see cref="IEmailSender"/>, the only caller of it.</summary>
public sealed class EmailOutboxHandler(IEmailSender sender) : IOutboxHandler
{
    public const string Type = "email";

    // Relaxed: the payload is stored, never put in HTML, and "Søren" reads better than "S\u00F8ren" in a dump.
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    string IOutboxHandler.Type => Type;

    public Task HandleAsync(string payload, CancellationToken ct) =>
        sender.SendAsync(JsonSerializer.Deserialize<EmailMessage>(payload, Json)
                         ?? throw new JsonException("Empty email payload"), ct);

    /// <summary>A 5xx refusal is for good (no such address, refused content); a 4xx one means "try later".</summary>
    public OutboxFailure Classify(Exception exception) => exception switch
    {
        SmtpCommandException { StatusCode: >= (SmtpStatusCode)500 } => OutboxFailure.Rejected,
        SmtpCommandException or SmtpProtocolException or MailKit.ServiceNotConnectedException => OutboxFailure.Unavailable,
        _ => OutboxService.ClassifyNetwork(exception),
    };
}
