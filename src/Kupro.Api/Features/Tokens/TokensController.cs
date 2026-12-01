using Kupro.Api.Auth;
using Kupro.Api.Common;
using Kupro.Api.Features.Beta;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kupro.Api.Features.Tokens;

/// <summary>The caller's API tokens. Agent tokens cannot manage tokens.</summary>
[ApiController]
[Route("api/v1/tokens")]
[Authorize(Policy = AuthExtensions.Policies.Human)]
public sealed class TokensController(ApiTokenService tokens) : ControllerBase
{
    /// <summary>List your active API tokens.</summary>
    [HttpGet(Name = "listApiTokens")]
    [NoAgentSurface(AgentSurface.Mcp, "Credential management stays with people; agents can't manage tokens.")]
    public async Task<IReadOnlyList<ApiTokenResponse>> List(CancellationToken ct) =>
        await tokens.ListAsync(User.GetUserId(), ct);

    /// <summary>Create an API token. The secret is returned once.</summary>
    [HttpPost(Name = "createApiToken")]
    [NoAgentSurface(AgentSurface.Mcp, "Credential management stays with people; agents can't manage tokens.")]
    [ProducesResponseType<CreatedApiTokenResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CreatedApiTokenResponse>> Create(CreateApiTokenRequest request, CancellationToken ct)
    {
        var (created, error, limit) = await tokens.CreateAsync(User.GetUserId(), User.GetTokenId(), request, ct);
        return (created, error) switch
        {
            ({ } token, _) => StatusCode(StatusCodes.Status201Created, token),
            (_, CreateApiTokenError.OutlivesCaller) => this.Problem(StatusCodes.Status403Forbidden, "token_outlives_caller",
                "A token can't create a token that expires later than itself; set expiresInDays."),
            (_, CreateApiTokenError.AgentCapReached) => AgentCapProblem(limit!),
            _ => this.Problem(StatusCodes.Status403Forbidden, "workspace_not_allowed",
                $"Cannot create this token in that workspace ({error})."),
        };
    }

    /// <summary>409 <c>agent_cap_reached</c> with <c>agents</c> and <c>agentLimit</c>, so clients can show both.</summary>
    private ObjectResult AgentCapProblem(AgentLimit limit)
    {
        var result = this.Problem(StatusCodes.Status409Conflict, "agent_cap_reached",
            $"{limit.Agents} of {limit.Limit} agents are in use: one agent per seat. Add a seat, or deactivate an agent.");
        var problem = (ProblemDetails)result.Value!;
        problem.Extensions["agents"] = limit.Agents;
        problem.Extensions["agentLimit"] = limit.Limit;
        return result;
    }

    /// <summary>Revoke an API token. Takes effect immediately.</summary>
    [HttpDelete("{id:guid}", Name = "revokeApiToken")]
    [NoAgentSurface(AgentSurface.Mcp, "Credential management stays with people; agents can't manage tokens.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct) =>
        await tokens.RevokeAsync(User.GetUserId(), id, ct)
            ? NoContent()
            : this.Problem(StatusCodes.Status404NotFound, "token_not_found");
}
