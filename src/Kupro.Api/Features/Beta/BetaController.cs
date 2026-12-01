using Kupro.Api.Auth;
using Kupro.Api.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Kupro.Api.Features.Beta;

/// <summary>The private beta's waitlist, posted from the public site's beta page (task 040). Anonymous.</summary>
[ApiController]
[Route("api/v1/waitlist")]
[AllowAnonymous]
[EnableCors(BetaSetup.SiteCors)]
[EnableRateLimiting(BetaSetup.WaitlistRateLimit)]
public sealed class WaitlistController(BetaService beta) : ControllerBase
{
    /// <summary>
    /// Join the waitlist: emails a confirmation link. Always 202 with the same body, whether the address is new, listed
    /// or invited, so it tells no one who is on the list.
    /// </summary>
    [HttpPost(Name = "joinWaitlist")]
    [NoAgentSurface(AgentSurface.Cli | AgentSurface.Mcp, "The site's sign-up form: anonymous, filled in by a person.")]
    [ProducesResponseType<WaitlistReceived>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<WaitlistReceived>> Join(JoinWaitlistRequest request, CancellationToken ct)
    {
        await beta.JoinAsync(request, ct);
        return StatusCode(StatusCodes.Status202Accepted, new WaitlistReceived(true));
    }

    /// <summary>Confirm a waitlist entry with the token from its email. The link works once.</summary>
    [HttpPost("confirm", Name = "confirmWaitlist")]
    [NoAgentSurface(AgentSurface.Cli | AgentSurface.Mcp, "A link in an email, opened in a browser.")]
    [ProducesResponseType<WaitlistConfirmed>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WaitlistConfirmed>> Confirm(WaitlistLinkRequest request, CancellationToken ct) =>
        await beta.ConfirmAsync(request.Token, ct) is { } confirmed
            ? confirmed
            : this.Problem(StatusCodes.Status404NotFound, "link_invalid", "This link was used already or is too old. Sign up again.");

    /// <summary>Remove yourself: deletes the waitlist entry and any invite not used yet for the address, at once.</summary>
    [HttpPost("remove", Name = "removeFromWaitlist")]
    [NoAgentSurface(AgentSurface.Cli | AgentSurface.Mcp, "A link in an email, opened in a browser.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Remove(WaitlistLinkRequest request, CancellationToken ct) =>
        await beta.RemoveAsync(request.Token, ct)
            ? NoContent()
            : this.Problem(StatusCodes.Status400BadRequest, "link_invalid", "This isn't a link from one of our emails.");
}

/// <summary>Your place in the private beta: may you create a workspace, are you on the waitlist (task 040).</summary>
[ApiController]
[Route("api/v1/beta")]
[Authorize(Policy = AuthExtensions.Policies.Human)]
public sealed class BetaController(BetaService beta) : ControllerBase
{
    /// <summary>Whether you may create a workspace, and whether your account email is on the waitlist.</summary>
    [HttpGet(Name = "getBetaStatus")]
    [NoAgentSurface(AgentSurface.Mcp, "Joining the beta is for people; agents work in workspaces that exist.")]
    public Task<BetaStatus> Get(CancellationToken ct) => beta.StatusAsync(User.GetUserId(), ct);

    /// <summary>
    /// Join the waitlist with your account email. A verified email is confirmed at once; otherwise a confirmation link
    /// is emailed.
    /// </summary>
    [HttpPost("waitlist", Name = "joinWaitlistSignedIn")]
    [NoAgentSurface(AgentSurface.Mcp, "Joining the beta is for people; agents work in workspaces that exist.")]
    public Task<BetaStatus> JoinWaitlist(JoinWaitlistSignedInRequest request, CancellationToken ct) =>
        beta.JoinSignedInAsync(User.GetUserId(), request, ct);

    /// <summary>
    /// Accept a beta invite: binds the link's invite to you, whatever email you signed up with, so you can create a
    /// workspace. The link works for one account and 30 days.
    /// </summary>
    [HttpPost("invites/claim", Name = "claimBetaInvite")]
    [NoAgentSurface(AgentSurface.Mcp, "Joining the beta is for people; agents work in workspaces that exist.")]
    [ProducesResponseType<BetaStatus>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BetaStatus>> Claim(WaitlistLinkRequest request, CancellationToken ct) =>
        await beta.ClaimInviteAsync(User.GetUserId(), request.Token, ct) is { } status
            ? status
            : this.Problem(StatusCodes.Status404NotFound, "invite_invalid",
                "This invite link doesn't work: it was voided, is older than 30 days, or another account opened it.");
}
