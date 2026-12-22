using Kupro.Api.Auth;
using Kupro.Api.Common;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;

namespace Kupro.Api.Features.Feedback;

/// <summary>Feedback keys (task 047 §4): the publishable keys a site's feedback widget sends reports with. Owners only.</summary>
[ApiController]
[Route("api/v1/workspaces/{workspace}/feedback")]
[WorkspaceRole(WorkspaceRole.Owner)]
public sealed class FeedbackKeysController(FeedbackKeyService keys, FeedbackIntakeService intake, FeedbackNotifications notifications) : ControllerBase
{
    private const string NoMcp = "Set up once by an Owner, in Settings or with `kupro feedback keys`; the MCP tool list stays small (ADR-001 IMP-003).";

    /// <summary>The workspace's feedback keys, active first, with their sites and button.</summary>
    [HttpGet("keys", Name = "listFeedbackKeys")]
    [NoAgentSurface(AgentSurface.Mcp, NoMcp)]
    public Task<IReadOnlyList<FeedbackKeyResponse>> List(CancellationToken ct) => keys.ListAsync(ct);

    /// <summary>
    /// Create a key for a site: its reports become issues labelled <c>feedback</c> in the project, filed by the
    /// workspace's <c>feedback</c> agent. The key is publishable: it goes in the page's source.
    /// </summary>
    [HttpPost("keys", Name = "createFeedbackKey")]
    [NoAgentSurface(AgentSurface.Mcp, NoMcp)]
    [ProducesResponseType<FeedbackKeyResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FeedbackKeyResponse>> Create(CreateFeedbackKeyRequest request, CancellationToken ct) =>
        this.Feedback(await keys.CreateAsync(request, ct), StatusCodes.Status201Created);

    /// <summary>Change a key's name, sites or button. The widget picks up the button within 5 minutes.</summary>
    [HttpPatch("keys/{id:guid}", Name = "updateFeedbackKey")]
    [NoAgentSurface(AgentSurface.Mcp, NoMcp)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<FeedbackKeyResponse>> Update(Guid id, UpdateFeedbackKeyRequest request, CancellationToken ct) =>
        this.ToResult(await keys.UpdateAsync(id, request, ct));

    /// <summary>Revoke a key: it takes no more reports, at once. The issues it filed stay.</summary>
    [HttpDelete("keys/{id:guid}", Name = "revokeFeedbackKey")]
    [NoAgentSurface(AgentSurface.Mcp, NoMcp)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct) =>
        await keys.RevokeAsync(id, ct) is { } error ? this.ToProblem(error) : NoContent();

    /// <summary>Who hears about the site's new reports (task 079), with whether each has confirmed. Never a link's token.</summary>
    [HttpGet("keys/{id:guid}/notifications", Name = "listFeedbackNotifications")]
    [NoAgentSurface(AgentSurface.Mcp, NoMcp)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<FeedbackNotifyTargetResponse>>> Notifications(Guid id, CancellationToken ct) =>
        this.ToResult(await notifications.ListAsync(id, ct));

    /// <summary>
    /// Add an address to the site's list. Your own verified Kupro address is on at once; any other first gets one email
    /// with a confirm button, and nothing else until someone there presses it. At most 20 addresses.
    /// </summary>
    [HttpPost("keys/{id:guid}/notifications", Name = "addFeedbackNotification")]
    [NoAgentSurface(AgentSurface.Mcp, NoMcp)]
    [ProducesResponseType<FeedbackNotifyTargetResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<FeedbackNotifyTargetResponse>> AddNotification(Guid id, AddFeedbackNotifyTargetRequest request, CancellationToken ct) =>
        this.ToResult(await notifications.AddAsync(id, request, ct), StatusCodes.Status201Created);

    /// <summary>Take an address off the site's list. Added again, it keeps whether it confirmed or stopped.</summary>
    [HttpDelete("keys/{id:guid}/notifications/{target:guid}", Name = "removeFeedbackNotification")]
    [NoAgentSurface(AgentSurface.Mcp, NoMcp)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveNotification(Guid id, Guid target, CancellationToken ct) =>
        await notifications.RemoveAsync(id, target, ct) is { } error ? this.ToProblem(error) : NoContent();

    /// <summary>
    /// Send the confirmation again, to an address that hasn't answered or that stopped the emails. One a day, three ever
    /// per address and site: 429 past that.
    /// </summary>
    [HttpPost("keys/{id:guid}/notifications/{target:guid}/resend", Name = "resendFeedbackNotification")]
    [NoAgentSurface(AgentSurface.Mcp, NoMcp)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<FeedbackNotifyTargetResponse>> ResendNotification(Guid id, Guid target, CancellationToken ct) =>
        this.ToResult(await notifications.ResendAsync(id, target, ct));

    /// <summary>
    /// What only Owners see of a feedback issue: the description before redaction, the unmasked screenshot, the marked
    /// spot and who sent it, with their email.
    /// </summary>
    [HttpGet("reports/{issue}", Name = "getFeedbackReport")]
    [PeopleOnly]
    [NoAgentSurface(AgentSurface.Cli | AgentSurface.Mcp,
        "The unmasked copy is for Owners on the web only (task 047 D2): every agent surface sees the masked issue.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FeedbackReportResponse>> Report(string issue, CancellationToken ct) =>
        this.Feedback(await intake.GetReportAsync(issue, ct));
}

/// <summary>
/// The feedback widget's intake (task 047 §2, direct mode). Anonymous: a browser sends its key in
/// <c>X-Kupro-Feedback-Key</c>, and the key's allowed sites are checked against the request's <c>Origin</c>.
/// </summary>
[ApiController]
[Route("api/v1/feedback")]
[AllowAnonymous]
[EnableCors(FeedbackSetup.Cors)]
public sealed class FeedbackIntakeController(FeedbackIntakeService intake) : ControllerBase
{
    private const string NoAgents = "A browser widget's intake, sent with a site's key; agents file issues directly.";

    /// <summary>
    /// The key's button: floating or not, its side, text and colour. Cached for 5 minutes. A request from one of the key's
    /// sites marks the key as seen there, which Settings shows as live.
    /// </summary>
    /// <param name="key">The publishable key, <c>kfb_pub_…</c>.</param>
    [HttpGet("config", Name = "getFeedbackConfig")]
    [NoAgentSurface(AgentSurface.Cli | AgentSurface.Mcp, NoAgents)]
    [ResponseCache(Duration = 300, Location = ResponseCacheLocation.Any)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<FeedbackAppearance>> Config([FromQuery] string? key, CancellationToken ct) =>
        this.Feedback(await intake.ConfigAsync(key, Request.Headers.Origin, ct));

    /// <summary>
    /// Send a report: it becomes an issue labelled <c>feedback</c> in the key's project. 401 for an unknown or revoked
    /// key, 403 from a site the key doesn't allow, 429 past the hourly limits.
    /// </summary>
    [HttpPost(Name = "sendFeedback")]
    [RequestSizeLimit(FeedbackScreenshot.MaxReportBytes)]
    [NoAgentSurface(AgentSurface.Cli | AgentSurface.Mcp, NoAgents)]
    [ProducesResponseType<FeedbackReceived>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<FeedbackReceived>> Send(FeedbackRequest request, CancellationToken ct) =>
        this.Feedback(await intake.SendAsync(
            Request.Headers[FeedbackIntakeService.KeyHeader], Request.Headers.Origin, HttpContext.Connection.RemoteIpAddress?.ToString(), request, ct),
            StatusCodes.Status201Created);
}

/// <summary>
/// The links in the emails to reporters (task 047 §3). Anonymous: the token is the whole permission. Posted by a page with
/// a button, as mail scanners open links.
/// </summary>
[ApiController]
[Route("api/v1/feedback/emails")]
[AllowAnonymous]
public sealed class FeedbackEmailsController(FeedbackUpdates updates, FeedbackNotifications notifications) : ControllerBase
{
    private const string NoAgents = "A link in an email, opened in a browser.";

    /// <summary>
    /// Confirm your address, to get emails about the feedback you sent or, from a site's notification list, about its new
    /// reports. The link works for 7 days.
    /// </summary>
    [HttpPost("confirm", Name = "confirmFeedbackEmails")]
    [NoAgentSurface(AgentSurface.Cli | AgentSurface.Mcp, NoAgents)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Confirm(FeedbackLinkRequest request, CancellationToken ct) =>
        await (request.Token.StartsWith(FeedbackNotifications.TokenPrefix, StringComparison.Ordinal)
                ? notifications.ConfirmAsync(request.Token, ct)
                : updates.ConfirmAsync(request.Token, ct))
            ? NoContent()
            : this.Problem(StatusCodes.Status404NotFound, "link_invalid", "This link is too old, or a newer one replaced it.");

    /// <summary>
    /// Stop every email about feedback you sent to this workspace's sites or, from a site's notification list, every
    /// email about its reports. Stopping twice is fine.
    /// </summary>
    [HttpPost("stop", Name = "stopFeedbackEmails")]
    [NoAgentSurface(AgentSurface.Cli | AgentSurface.Mcp, NoAgents)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Stop(FeedbackLinkRequest request, CancellationToken ct) =>
        await (request.Token.StartsWith(FeedbackNotifications.TokenPrefix, StringComparison.Ordinal)
                ? notifications.StopAsync(request.Token, ct)
                : updates.StopAsync(request.Token, ct))
            ? NoContent()
            : this.Problem(StatusCodes.Status400BadRequest, "link_invalid", "This isn't a link from one of our emails.");
}

/// <summary>
/// Kupro's own feedback button (task 047 §5): someone signed in reports a problem with Kupro itself, to the workspace
/// of the server's operator.
/// </summary>
[ApiController]
[Route("api/v1/me/feedback")]
[Authorize(Policy = AuthExtensions.Policies.Human)]
public sealed class OwnFeedbackController(OwnFeedbackService feedback) : ControllerBase
{
    private const string NoAgents = "Kupro's own feedback button, with a screenshot of the web app; it exists only there.";

    /// <summary>Whether this server takes feedback about Kupro itself, and how the button looks.</summary>
    [HttpGet(Name = "getOwnFeedback")]
    [NoAgentSurface(AgentSurface.Cli | AgentSurface.Mcp, NoAgents)]
    public Task<OwnFeedbackResponse> Get(CancellationToken ct) => feedback.ButtonAsync(ct);

    /// <summary>
    /// Report a problem with Kupro to the people who run this server. You are the reporter: whoever the body names is
    /// ignored. 403 <c>feedback_off</c> when the server takes none, 429 past the hourly limits.
    /// </summary>
    [HttpPost(Name = "sendOwnFeedback")]
    [RequestSizeLimit(FeedbackScreenshot.MaxReportBytes)]
    [NoAgentSurface(AgentSurface.Cli | AgentSurface.Mcp, NoAgents)]
    [ProducesResponseType<FeedbackReceived>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<FeedbackReceived>> Send(FeedbackRequest request, CancellationToken ct) =>
        this.Feedback(await feedback.SendAsync(User.GetUserId(), request, ct), StatusCodes.Status201Created);
}

internal static class FeedbackResults
{
    /// <summary>Feedback's own codes; the rest map as for issues.</summary>
    public static ActionResult<T> Feedback<T>(this ControllerBase controller, IssueResult<T> result, int successStatus = StatusCodes.Status200OK) =>
        result.Error is { Code: "feedback_key_invalid" or "origin_not_allowed" or "feedback_web_only" or "feedback_off" or "feedback_rate_limited" or "project_not_found" } error
            ? controller.Problem(error.Code switch
            {
                "feedback_key_invalid" => StatusCodes.Status401Unauthorized,
                "origin_not_allowed" or "feedback_web_only" or "feedback_off" => StatusCodes.Status403Forbidden,
                "project_not_found" => StatusCodes.Status404NotFound,
                _ => StatusCodes.Status429TooManyRequests,
            }, error.Code, error.Detail)
            : controller.ToResult(result, successStatus);
}
