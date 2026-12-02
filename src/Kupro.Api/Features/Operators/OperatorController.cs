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
public sealed class OperatorController(OperatorService operators) : ControllerBase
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

    /// <summary>Every operator action, newest first: who, what, when, and the note.</summary>
    /// <param name="limit">Page size 1-200, default 50.</param>
    /// <param name="cursor">nextCursor from the previous page.</param>
    [HttpGet("actions", Name = "listOperatorActions")]
    public Task<OperatorLogPage> ListActions(
        [FromQuery, Range(1, OperatorService.MaxLimit)] int? limit, [FromQuery, StringLength(20)] string? cursor, CancellationToken ct) =>
        operators.ListActionsAsync(limit, cursor, ct);
}
