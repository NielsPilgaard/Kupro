using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.AspNetCore.Mvc;

namespace Kupro.Api.Features.Decisions;

/// <summary>Decisions on an issue (task 091). <c>decision</c> is its number on the issue: <c>D1</c>.</summary>
[ApiController]
[Route("api/v1/workspaces/{workspace}/issues/{key}/decisions")]
public sealed class DecisionsController(DecisionService decisions) : ControllerBase
{
    /// <summary>An issue's decisions with their options, proposals, outcomes and code.</summary>
    [HttpGet(Name = "listDecisions")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<DecisionResponse>>> List(string key, CancellationToken ct) =>
        this.ToResult(await decisions.ListAsync(key, ct));

    /// <summary>Propose decisions, all or nothing. They stay open until a person decides.</summary>
    [HttpPost(Name = "proposeDecisions")]
    [WorkspaceRole(WorkspaceRole.Member)]
    [ProducesResponseType<IReadOnlyList<DecisionResponse>>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<IReadOnlyList<DecisionResponse>>> Propose(string key, ProposeDecisionsRequest request, CancellationToken ct) =>
        this.ToResult(await decisions.ProposeAsync(key, request.Items, ct), StatusCodes.Status201Created);

    /// <summary>Change a decision. A new question or new options reopen a decided one; an agent can't do that.</summary>
    [HttpPatch("{decision}", Name = "updateDecision")]
    [WorkspaceRole(WorkspaceRole.Member)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DecisionResponse>> Update(string key, string decision, UpdateDecisionRequest request, CancellationToken ct) =>
        this.ToResult(await decisions.UpdateAsync(key, decision, request, ct));

    /// <summary>Decide: one of the options, or something else in words, with the reason. Only a person can; an agent token gets <c>decision_not_human</c>.</summary>
    [HttpPut("{decision}/outcome", Name = "decide")]
    [WorkspaceRole(WorkspaceRole.Member)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DecisionResponse>> Decide(string key, string decision, DecideRequest request, CancellationToken ct) =>
        this.ToResult(await decisions.DecideAsync(key, decision, request, ct));

    /// <summary>Reopen a decision. Its outcome is kept under <c>earlier</c>. Only a person can.</summary>
    [HttpDelete("{decision}/outcome", Name = "reopenDecision")]
    [WorkspaceRole(WorkspaceRole.Member)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DecisionResponse>> Reopen(string key, string decision, CancellationToken ct) =>
        this.ToResult(await decisions.ReopenAsync(key, decision, ct));
}
