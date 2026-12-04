using Kupro.Api.Common;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.AspNetCore.Mvc;

namespace Kupro.Api.Features.Beta;

/// <summary>
/// Asking Kupro for more AI hours during the private beta (task 043). The request's state is on the usage in
/// <c>GET …/meeting-settings</c> and the meeting tool's <c>usage</c> action.
/// </summary>
[ApiController]
[Route("api/v1/workspaces/{workspace}/ai/hours-requests")]
public sealed class HoursRequestsController(HoursRequestService hours) : ControllerBase
{
    /// <summary>
    /// Ask Kupro for more AI hours this month: from 80 % used, in the private beta, by an Owner or Member (an agent asks
    /// for the person it acts for). One request per workspace and month: asking again joins it, and a note replaces your
    /// earlier one. A workspace's first request is granted at once; later ones are read by Kupro, who replies by email.
    /// </summary>
    [HttpPost(Name = "askForAiHours")]
    [WorkspaceRole(WorkspaceRole.Member)]
    [ProducesResponseType<HoursRequestState>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<HoursRequestState>> Ask(AskForHoursRequest? request, CancellationToken ct)
    {
        var (result, state) = await hours.AskAsync(request ?? new AskForHoursRequest(), ct);
        return result switch
        {
            AskForHoursResult.Ok => state!,
            AskForHoursResult.NotLow => this.Problem(StatusCodes.Status409Conflict, "hours_not_low",
                "Asking for more hours opens once 80 % of this month's hours are used."),
            AskForHoursResult.Declined => this.Problem(StatusCodes.Status409Conflict, "hours_request_declined",
                "Kupro declined more hours this month; they start again on the 1st."),
            AskForHoursResult.Forbidden => this.Problem(StatusCodes.Status403Forbidden, "insufficient_role",
                "The person this agent acts for must be an active Owner or Member to ask."),
            _ => this.Problem(StatusCodes.Status404NotFound, "hours_requests_off", "Asking for more AI hours is only for Kupro's private beta."),
        };
    }
}
