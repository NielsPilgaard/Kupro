using System.ComponentModel.DataAnnotations;
using Kupro.Api.Features.Issues;

namespace Kupro.Api.Features.Feedback;

/// <param name="Trigger">floating: the widget's own button; none: the host opens it from its own button.</param>
/// <param name="Position">Where the floating button sits.</param>
/// <param name="ButtonText">The floating button's text; the widget's own ("Feedback") when null.</param>
/// <param name="Accent">The button's colour, <c>#rrggbb</c>; the widget's own when null.</param>
public sealed record FeedbackAppearance(FeedbackTrigger Trigger, FeedbackPosition Position, string? ButtonText, string? Accent);

/// <param name="Name">What the key is for, e.g. the site's name.</param>
/// <param name="Project">Project key the reports are filed in.</param>
/// <param name="Origins">Sites the widget may send from: a host (<c>example.com</c>, https assumed) or an origin
/// (<c>https://app.example.com</c>, <c>http://localhost:5173</c>). Up to 20.</param>
/// <param name="Trigger">Default floating.</param>
/// <param name="Position">Default bottomRight.</param>
/// <param name="ButtonText">Floating button text; default the widget's own.</param>
/// <param name="Accent">Button colour <c>#rrggbb</c>; default the widget's own.</param>
/// <param name="StatusEmails">Email reporters when their issue is received, in progress, fixed or closed, once they confirmed
/// their address. Default true.</param>
/// <param name="Notify">How often the site's notification list hears about new reports: each, daily or off. Default
/// each. The list starts with you.</param>
/// <param name="NotifyAtUtc">When the daily email goes out, in UTC, e.g. <c>07:00:00</c>. Default 07:00.</param>
public sealed record CreateFeedbackKeyRequest(
    [Required, StringLength(100, MinimumLength = 1)] string Name,
    [Required, StringLength(10)] string Project,
    [Required, MinLength(1), MaxLength(FeedbackKeyService.MaxOrigins)] IReadOnlyList<string> Origins,
    FeedbackTrigger Trigger = FeedbackTrigger.Floating,
    FeedbackPosition Position = FeedbackPosition.BottomRight,
    [StringLength(40)] string? ButtonText = null,
    [RegularExpression(FeedbackKeyService.AccentPattern)] string? Accent = null,
    bool StatusEmails = true,
    FeedbackNotify Notify = FeedbackNotify.Each,
    TimeOnly? NotifyAtUtc = null);

/// <summary>Only the fields you set change.</summary>
/// <param name="Name">New name.</param>
/// <param name="Origins">Replaces the allowed sites.</param>
/// <param name="Trigger">floating or none.</param>
/// <param name="Position">bottomRight or bottomLeft.</param>
/// <param name="ButtonText">New button text; empty goes back to the widget's own.</param>
/// <param name="Accent">New colour <c>#rrggbb</c>; empty goes back to the widget's own.</param>
/// <param name="StatusEmails">Turn emails to reporters on or off.</param>
/// <param name="Notify">each, daily or off.</param>
/// <param name="NotifyAtUtc">When the daily email goes out, in UTC, e.g. <c>07:00:00</c>.</param>
public sealed record UpdateFeedbackKeyRequest(
    [StringLength(100, MinimumLength = 1)] string? Name = null,
    [MinLength(1), MaxLength(FeedbackKeyService.MaxOrigins)] IReadOnlyList<string>? Origins = null,
    FeedbackTrigger? Trigger = null,
    FeedbackPosition? Position = null,
    [StringLength(40)] string? ButtonText = null,
    [RegularExpression($"^$|{FeedbackKeyService.AccentPattern}")] string? Accent = null,
    bool? StatusEmails = null,
    FeedbackNotify? Notify = null,
    TimeOnly? NotifyAtUtc = null);

/// <param name="Key">The publishable key, <c>kfb_pub_…</c>: it may sit in a page's source.</param>
/// <param name="Project">Project key the reports are filed in.</param>
/// <param name="Origins">Allowed origins, normalised.</param>
/// <param name="LastUsedAt">When the last report came through it.</param>
/// <param name="RevokedAt">Set once revoked: the key takes no more reports.</param>
/// <param name="StatusEmails">Whether reporters get an email when their issue moves.</param>
/// <param name="Notify">How often the notification list hears about new reports.</param>
/// <param name="NotifyAtUtc">When the daily email goes out, in UTC.</param>
/// <param name="Notified">Addresses on the list that confirmed.</param>
/// <param name="NotifyWaiting">Addresses on the list that haven't confirmed yet.</param>
public sealed record FeedbackKeyResponse(
    Guid Id,
    string Name,
    string Key,
    string Project,
    IReadOnlyList<string> Origins,
    FeedbackAppearance Appearance,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset? RevokedAt,
    DateTimeOffset? LastSeenAt,
    bool StatusEmails,
    FeedbackNotify Notify,
    TimeOnly NotifyAtUtc,
    int Notified,
    int NotifyWaiting);

/// <summary>A report from the feedback widget. The browser sends it with its key in <c>X-Kupro-Feedback-Key</c>.</summary>
/// <param name="Description">What the reporter wrote. Members see it with emails, phone, CPR and card numbers replaced.</param>
/// <param name="DescriptionRedacted">The host's own redacted copy; used as is instead of Kupro's redaction.</param>
/// <param name="Screenshot">The page as the reporter saw it, when they kept "Attach screenshot" on.</param>
/// <param name="Mark">The spot the reporter marked on the screenshot.</param>
/// <param name="Actions">The last clicks, page changes, requests and errors, oldest first; up to 100.</param>
/// <param name="Context">Browser, screen and page.</param>
/// <param name="Outline">The page's landmarks, headings and controls as compact JSON, for agents that can't see the screenshot.</param>
/// <param name="Reporter">Who sent it, as the host knows them.</param>
/// <param name="SubmissionId">The sender's own id for this report. Sent again with the same id, it files nothing new and
/// answers with the first one's reference.</param>
/// <param name="Kind">What the reporter says it is: the issue gets it as a label.</param>
/// <param name="Priority">How important the reporter says it is: the issue's priority.</param>
public sealed record FeedbackRequest(
    [Required, StringLength(FeedbackRequest.MaxDescription, MinimumLength = 1)] string Description,
    [StringLength(FeedbackRequest.MaxDescription)] string? DescriptionRedacted = null,
    FeedbackScreenshot? Screenshot = null,
    FeedbackMark? Mark = null,
    [MaxLength(100)] IReadOnlyList<FeedbackAction>? Actions = null,
    FeedbackContext? Context = null,
    [StringLength(20_000)] string? Outline = null,
    FeedbackReporter? Reporter = null,
    Guid? SubmissionId = null,
    FeedbackKind? Kind = null,
    IssuePriority Priority = IssuePriority.None)
{
    public const int MaxDescription = 5000;
}

/// <summary>What a report is about; each is a label.</summary>
public enum FeedbackKind
{
    Bug,
    Idea,
}

/// <param name="ContentType">image/png, image/jpeg or image/webp; both copies are this type.</param>
/// <param name="Masked">The screenshot with field text and <c>[data-sensitive]</c> hidden: what members see. Base64, up to 5 MB.</param>
/// <param name="Raw">The screenshot as is: Owners only. Base64, up to 5 MB.</param>
public sealed record FeedbackScreenshot(
    [Required, AllowedValues("image/png", "image/jpeg", "image/webp")] string ContentType,
    [Required, MinLength(8), MaxLength(FeedbackScreenshot.MaxBytes)] byte[] Masked,
    [MinLength(8), MaxLength(FeedbackScreenshot.MaxBytes)] byte[]? Raw = null)
{
    public const int MaxBytes = 5 * 1024 * 1024;

    /// <summary>A whole report: both copies as base64 in the JSON, and the rest. web/nginx.conf lets as much through.</summary>
    public const long MaxReportBytes = (MaxBytes * 2L * 4 / 3) + (256 * 1024);
}

/// <param name="X">0 at the left edge, 1 at the right.</param>
/// <param name="Y">0 at the top, 1 at the bottom.</param>
public sealed record FeedbackMark([Range(0.0, 1.0)] double X, [Range(0.0, 1.0)] double Y);

public enum FeedbackActionKind
{
    Route,
    Click,
    Request,
    Error,
    Resize,
}

/// <param name="At">When it happened, in the browser's clock.</param>
/// <param name="Label">The route pattern, the control's test id or name, <c>GET /issues/:id 500 (120 ms)</c> or the error.</param>
public sealed record FeedbackAction(DateTimeOffset At, FeedbackActionKind Kind, [Required, StringLength(300)] string Label);

/// <param name="Route">The route pattern, never the URL: <c>/:slug/issues/:key</c>.</param>
/// <param name="Extra">The host's own context, e.g. its role or plan. Up to 20 entries.</param>
public sealed record FeedbackContext(
    [StringLength(60)] string? Browser = null,
    [StringLength(60)] string? Os = null,
    [Range(0, 100_000)] int? ViewportWidth = null,
    [Range(0, 100_000)] int? ViewportHeight = null,
    [Range(0.1, 10)] double? PixelRatio = null,
    [AllowedValues("light", "dark", null)] string? ColorScheme = null,
    [StringLength(35)] string? Locale = null,
    [StringLength(64)] string? TimeZone = null,
    [StringLength(300)] string? Route = null,
    [StringLength(40)] string? AppVersion = null,
    [MaxLength(20)] IReadOnlyDictionary<string, string>? Extra = null);

/// <param name="Ref">The host's own id for the person.</param>
/// <param name="Email">Where status emails go, once the reporter confirms it by the link in the first one.</param>
public sealed record FeedbackReporter(
    [StringLength(100)] string? Ref = null,
    [StringLength(100)] string? Name = null,
    [EmailAddress, StringLength(320)] string? Email = null);

/// <summary>Whether the reporter hears more by email.</summary>
public enum FeedbackNotice
{
    /// <summary>No emails: none asked for, or the site has them off.</summary>
    None,

    /// <summary>Emails come once the address is confirmed, by a link sent to it.</summary>
    Confirm,

    /// <summary>Emails come.</summary>
    On,
}

/// <param name="Reference">The issue the report became, e.g. <c>WEB-12</c>, for the reporter to quote.</param>
/// <param name="Updates">none, confirm (once the reporter confirms their address) or on.</param>
public sealed record FeedbackReceived(string Reference, FeedbackNotice Updates);

/// <param name="Token">The token from the email's link.</param>
public sealed record FeedbackLinkRequest([Required, StringLength(500, MinimumLength = 1)] string Token);

/// <param name="Button">How Kupro's own feedback button looks; null when this server shows none.</param>
public sealed record OwnFeedbackResponse(FeedbackAppearance? Button);

/// <summary>What only Owners see of a feedback issue (task 047 D2).</summary>
/// <param name="Issue">The issue key.</param>
/// <param name="Description">The description as the reporter wrote it, before redaction.</param>
/// <param name="RawScreenshot">Attachment id of the unmasked screenshot; read it with getAttachment.</param>
/// <param name="Key">Name of the key it came through.</param>
public sealed record FeedbackReportResponse(
    string Issue,
    string Description,
    Guid? RawScreenshot,
    FeedbackMark? Mark,
    FeedbackReporter? Reporter,
    string? Key,
    DateTimeOffset CreatedAt);

/// <param name="Address">An email address: a person or a shared inbox.</param>
/// <param name="Channel">Default email, the only one so far.</param>
public sealed record AddFeedbackNotifyTargetRequest(
    [Required, StringLength(320, MinimumLength = 3)] string Address,
    [EnumDataType(typeof(FeedbackNotifyChannel))] FeedbackNotifyChannel Channel = FeedbackNotifyChannel.Email);

/// <summary>confirmed: gets the emails. waiting: has a confirmation and gets nothing else until they press it. stopped: said no more.</summary>
public enum FeedbackNotifyState
{
    Confirmed,
    Waiting,
    Stopped,
}

/// <param name="ConfirmSentAt">When the newest confirmation went out.</param>
/// <param name="CanResend">A new confirmation may go out now: one a day, three ever.</param>
public sealed record FeedbackNotifyTargetResponse(
    Guid Id,
    FeedbackNotifyChannel Channel,
    string Address,
    FeedbackNotifyState State,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ConfirmSentAt,
    DateTimeOffset? ConfirmedAt,
    DateTimeOffset? StoppedAt,
    bool CanResend);
