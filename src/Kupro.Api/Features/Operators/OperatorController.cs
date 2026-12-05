using System.ComponentModel.DataAnnotations;
using Kupro.Api.Auth;
using Kupro.Api.Common;
using Kupro.Api.Features.Beta;
using Microsoft.AspNetCore.Mvc;

namespace Kupro.Api.Features.Operators;

/// <summary>
/// The operator backoffice (task 040): every workspace's counts, the waitlist and beta invites. Kupro's staff only;
/// counts and metadata, never workspace content.
/// </summary>
[ApiController]
[Route("api/v1/operator")]
[Operator]
public sealed class OperatorController(OperatorService operators, OperatorHoursService hours) : ControllerBase
{
    /// <summary>Every workspace with its owners, seats, guests, agents, beta start, AI spend this month and last activity. Newest first.</summary>
    /// <param name="q">Search by name, slug or owner email.</param>
    /// <param name="limit">Page size 1-200, default 50.</param>
    /// <param name="cursor">nextCursor from the previous page.</param>
    [HttpGet("workspaces", Name = "listOperatorWorkspaces")]
    public Task<OperatorWorkspacePage> ListWorkspaces(
        [FromQuery, StringLength(200)] string? q, [FromQuery, Range(1, OperatorService.MaxLimit)] int? limit,
        [FromQuery, StringLength(20)] string? cursor, CancellationToken ct) =>
        operators.ListWorkspacesAsync(q, limit, cursor, ct);

    /// <summary>One workspace's counts, the invite it was created with, and the operator actions on it.</summary>
    [HttpGet("workspaces/{slug}", Name = "getOperatorWorkspace")]
    [ProducesResponseType<OperatorWorkspaceDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<OperatorWorkspaceDetail>> GetWorkspace(string slug, CancellationToken ct) =>
        await operators.GetWorkspaceAsync(slug, ct) is { } detail
            ? detail
            : this.Problem(StatusCodes.Status404NotFound, "workspace_not_found");

    /// <summary>The waitlist, oldest sign-up first, with the people who came in through it. Filter by status, answers and language.</summary>
    /// <param name="status">unconfirmed, waiting, invited or accepted.</param>
    /// <param name="teamSize">one, twoToFive, sixToTwenty or twentyOnePlus.</param>
    /// <param name="currentTool">jira, azureDevOps, linear, gitHubIssues, trello, other or none.</param>
    /// <param name="aiAgents">yes, sometimes or no.</param>
    /// <param name="language">en or da.</param>
    /// <param name="q">Search by email.</param>
    /// <param name="limit">Page size 1-200, default 50.</param>
    /// <param name="cursor">nextCursor from the previous page.</param>
    [HttpGet("waitlist", Name = "listOperatorWaitlist")]
    public Task<OperatorWaitlistPage> ListWaitlist(
        [FromQuery] WaitlistStatus? status, [FromQuery] TeamSize? teamSize, [FromQuery] CurrentTool? currentTool,
        [FromQuery] AiAgentUse? aiAgents, [FromQuery, AllowedValues("en", "da", null)] string? language,
        [FromQuery, StringLength(200)] string? q, [FromQuery, Range(1, OperatorService.MaxLimit)] int? limit,
        [FromQuery, StringLength(20)] string? cursor, CancellationToken ct) =>
        operators.ListWaitlistAsync(new WaitlistQuery(status, teamSize, currentTool, aiAgents, language, q), limit, cursor, ct);

    /// <summary>Beta invites, newest first.</summary>
    /// <param name="status">pending, expired, accepted, used or voided.</param>
    /// <param name="q">Search by email.</param>
    /// <param name="limit">Page size 1-200, default 50.</param>
    /// <param name="cursor">nextCursor from the previous page.</param>
    [HttpGet("invites", Name = "listOperatorInvites")]
    public Task<OperatorInvitePage> ListInvites(
        [FromQuery] BetaInviteStatus? status, [FromQuery, StringLength(200)] string? q,
        [FromQuery, Range(1, OperatorService.MaxLimit)] int? limit, [FromQuery, StringLength(20)] string? cursor, CancellationToken ct) =>
        operators.ListInvitesAsync(status, q, limit, cursor, ct);

    /// <summary>
    /// Invite confirmed waitlist entries (one or a batch; ones not confirmed or already invited are skipped) or any
    /// email. Each gets a single-use link to create a workspace, valid 30 days, in their language.
    /// </summary>
    [HttpPost("invites", Name = "createBetaInvites")]
    [NoAgentSurface(AgentSurface.Mcp, "Invites email real people: an operator sends them, not an agent.")]
    [ProducesResponseType<BetaInvitesSent>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BetaInvitesSent>> Invite(CreateBetaInvitesRequest request, CancellationToken ct)
    {
        var (result, sent) = await operators.InviteAsync(User.GetUserId(), request, ct);
        return result == OperatorChangeResult.Ok
            ? StatusCode(StatusCodes.Status201Created, sent)
            : this.Problem(StatusCodes.Status409Conflict, "already_invited", "That email has an invite out already, or is in the beta.");
    }

    /// <summary>Re-send an invite not opened yet: a new link for 30 days; the old link stops working.</summary>
    [HttpPost("invites/{id:guid}/resend", Name = "resendBetaInvite")]
    [NoAgentSurface(AgentSurface.Mcp, "Invites email real people: an operator sends them, not an agent.")]
    [ProducesResponseType<OperatorInvite>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<OperatorInvite>> Resend(Guid id, CancellationToken ct)
    {
        var (result, invite) = await operators.ResendAsync(User.GetUserId(), id, ct);
        return result switch
        {
            OperatorChangeResult.Ok => invite!,
            OperatorChangeResult.NotPending => this.Problem(StatusCodes.Status409Conflict, "invite_not_pending",
                "Only an invite nobody has opened can be re-sent. This one was opened or voided."),
            _ => this.Problem(StatusCodes.Status404NotFound, "invite_not_found"),
        };
    }

    /// <summary>Void an invite no workspace was created with. Its link stops working.</summary>
    [HttpDelete("invites/{id:guid}", Name = "voidBetaInvite")]
    [NoAgentSurface(AgentSurface.Mcp, "Invites email real people: an operator sends them, not an agent.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Void(Guid id, CancellationToken ct) =>
        await operators.VoidAsync(User.GetUserId(), id, ct) switch
        {
            OperatorChangeResult.Ok => NoContent(),
            OperatorChangeResult.Used => this.Problem(StatusCodes.Status409Conflict, "invite_used",
                "A workspace was created with this invite; it can't be voided."),
            _ => this.Problem(StatusCodes.Status404NotFound, "invite_not_found"),
        };

    /// <summary>
    /// Requests for more AI hours (task 043): open ones oldest first, then decided ones newest first. Each has who asked,
    /// their note, the month's numbers, earlier grants and the last three months; the page has this month's median hours per seat.
    /// </summary>
    /// <param name="status">open, granted or declined.</param>
    /// <param name="limit">Page size 1-200, default 50.</param>
    /// <param name="cursor">nextCursor from the previous page.</param>
    [HttpGet("hours-requests", Name = "listOperatorHoursRequests")]
    public Task<OperatorHoursPage> ListHoursRequests(
        [FromQuery] HoursRequestStatus? status, [FromQuery, Range(1, OperatorService.MaxLimit)] int? limit,
        [FromQuery, StringLength(20)] string? cursor, CancellationToken ct) =>
        hours.ListAsync(status, limit, cursor, ct);

    /// <summary>Add whole hours to an open request's month. They end on the 1st. Emails the people who asked, the Owners and billing.</summary>
    [HttpPost("hours-requests/{id:guid}/grant", Name = "grantAiHours")]
    [NoAgentSurface(AgentSurface.Mcp, "Grants spend Kupro's money and email people: an operator decides, not an agent.")]
    [ProducesResponseType<OperatorHoursRequest>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<OperatorHoursRequest>> GrantHours(Guid id, GrantHoursRequest request, CancellationToken ct)
    {
        var (result, row) = await hours.GrantAsync(User.GetUserId(), id, request, ct);
        return result switch
        {
            HoursDecisionResult.Ok => row!,
            HoursDecisionResult.Decided => this.Problem(StatusCodes.Status409Conflict, "hours_request_not_open",
                "Only an open request can be granted. A granted one reopens when its people ask again; a declined one stays declined for the month."),
            HoursDecisionResult.Changed => this.Problem(StatusCodes.Status409Conflict, "hours_request_changed",
                "The request has had a grant since you looked: it was granted, then reopened. Look at it again before adding more."),
            _ => this.Problem(StatusCodes.Status404NotFound, "hours_request_not_found"),
        };
    }

    /// <summary>Decline an open request for the month. The note is the reply they read, in the email and the app.</summary>
    [HttpPost("hours-requests/{id:guid}/decline", Name = "declineAiHours")]
    [NoAgentSurface(AgentSurface.Mcp, "Declines email people with the operator's reply: an operator decides, not an agent.")]
    [ProducesResponseType<OperatorHoursRequest>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<OperatorHoursRequest>> DeclineHours(Guid id, DeclineHoursRequest request, CancellationToken ct)
    {
        var (result, row) = await hours.DeclineAsync(User.GetUserId(), id, request, ct);
        return result switch
        {
            HoursDecisionResult.Ok => row!,
            HoursDecisionResult.Decided => this.Problem(StatusCodes.Status409Conflict, "hours_request_not_open",
                "Only an open request can be declined."),
            _ => this.Problem(StatusCodes.Status404NotFound, "hours_request_not_found"),
        };
    }

    /// <summary>
    /// Kupro-paid AI usage per workspace and month, newest month first, with each month's median and 90th-percentile hours
    /// per seat, how many ran out, and Kupro's AI cost per seat: the numbers for the price and the hours per seat.
    /// </summary>
    /// <param name="months">Months back, 1-12, default 6.</param>
    [HttpGet("ai-usage", Name = "getOperatorAiUsage")]
    public Task<OperatorAiUsage> AiUsage([FromQuery, Range(1, 12)] int? months, CancellationToken ct) =>
        hours.UsageAsync(months ?? 6, ct);

    /// <summary>Every operator action, newest first: who, what, when, and the note.</summary>
    /// <param name="limit">Page size 1-200, default 50.</param>
    /// <param name="cursor">nextCursor from the previous page.</param>
    [HttpGet("actions", Name = "listOperatorActions")]
    public Task<OperatorLogPage> ListActions(
        [FromQuery, Range(1, OperatorService.MaxLimit)] int? limit, [FromQuery, StringLength(20)] string? cursor, CancellationToken ct) =>
        operators.ListActionsAsync(limit, cursor, ct);
}
