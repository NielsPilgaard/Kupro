using Kupro.Api.Common;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Kupro.Api.Features.Issues;

/// <summary>Issues, addressed by key (<c>KUP-12</c>). Mutations accept an <c>Idempotency-Key</c> header.</summary>
[ApiController]
[Route("api/v1/workspaces/{workspace}/issues")]
public sealed class IssuesController(IssueService issues) : ControllerBase
{
    /// <summary>List issues with filters and cursor pagination.</summary>
    [HttpGet(Name = "listIssues")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IssuePage>> List([FromQuery] IssueQuery query, CancellationToken ct) =>
        this.ToResult(await issues.ListAsync(query, ct));

    /// <summary>Get an issue with its children, relations and labels.</summary>
    [HttpGet("{key}", Name = "getIssue")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IssueDetail>> Get(string key, CancellationToken ct) =>
        await issues.GetAsync(key, ct) is { } issue ? issue : this.ToProblem(await issues.MissingAsync(key, ct));

    /// <summary>Create an issue.</summary>
    [HttpPost(Name = "createIssue")]
    [WorkspaceRole(WorkspaceRole.Member)]
    [ProducesResponseType<IssueDetail>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IssueDetail>> Create(CreateIssueRequest request, CancellationToken ct) =>
        this.ToResult(await issues.CreateAsync(request, ct), StatusCodes.Status201Created);

    /// <summary>Create up to 100 issues at once, all-or-nothing.</summary>
    [HttpPost("bulk", Name = "createIssues")]
    [WorkspaceRole(WorkspaceRole.Member)]
    [ProducesResponseType<IReadOnlyList<IssueSummary>>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyList<IssueSummary>>> CreateMany(CreateIssuesRequest request, CancellationToken ct) =>
        this.ToResult(await issues.CreateManyAsync(request.Issues, ct), StatusCodes.Status201Created);

    /// <summary>Update an issue. Only fields you send change; list fields in <c>clear</c> to empty them.</summary>
    [HttpPatch("{key}", Name = "updateIssue")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [WorkspaceRole(WorkspaceRole.Member)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<IssueDetail>> Update(string key, UpdateIssueRequest request, CancellationToken ct) =>
        this.ToResult(await issues.UpdateAsync(key, request, ct));

    /// <summary>An issue's description as it was at a version.</summary>
    /// <param name="key">Issue key.</param>
    /// <param name="version">From 1 to the issue's <c>version</c>. If its text wasn't kept, the next one that was answers.</param>
    /// <param name="ct">Cancellation token.</param>
    [HttpGet("{key}/versions/{version:int}", Name = "getIssueVersion")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IssueVersionResponse>> GetVersion(string key, int version, CancellationToken ct) =>
        this.ToResult(await issues.GetVersionAsync(key, version, ct));

    /// <summary>What changed in an issue's description between two versions, as a unified diff.</summary>
    /// <param name="key">Issue key.</param>
    /// <param name="from">The version to start at.</param>
    /// <param name="to">The version to end at; default the current one.</param>
    /// <param name="ct">Cancellation token.</param>
    [HttpGet("{key}/diff", Name = "diffIssue")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IssueDiffResponse>> Diff(string key, [FromQuery, BindRequired] int from, [FromQuery] int? to = null, CancellationToken ct = default) =>
        this.ToResult(await issues.DiffAsync(key, from, to, ct));

    /// <summary>What deleting an issue would take with it, and what stops it.</summary>
    [HttpGet("{key}/deletion", Name = "getIssueDeletion")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IssueDeletionCheck>> GetDeletion(string key, CancellationToken ct) =>
        this.ToResult(await issues.CheckDeletionAsync(key, ct));

    /// <summary>
    /// Delete an issue for good, with its comments, files and history. Its sub-issues go too when <c>withSubIssues</c>
    /// is set. Members delete what they created, Owners anything. Refused when time was logged on it or it is part of a
    /// closed sprint; set the state to canceled instead.
    /// </summary>
    /// <param name="key">Issue key.</param>
    /// <param name="withSubIssues">Also delete everything under it. Required when it has any.</param>
    /// <param name="version">The check's version: refused with 409 if the sub-issues are no longer the same.</param>
    /// <param name="ct">Cancellation token.</param>
    [HttpDelete("{key}", Name = "deleteIssue")]
    [WorkspaceRole(WorkspaceRole.Member)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(string key, [FromQuery] bool withSubIssues = false, [FromQuery] string? version = null, CancellationToken ct = default) =>
        await issues.DeleteAsync(key, withSubIssues, version, ct) is { } error ? this.ToProblem(error) : NoContent();

    /// <summary>Update up to 100 issues at once, all-or-nothing.</summary>
    [HttpPatch("bulk", Name = "updateIssues")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [WorkspaceRole(WorkspaceRole.Member)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<IReadOnlyList<IssueSummary>>> UpdateMany(UpdateIssuesRequest request, CancellationToken ct) =>
        this.ToResult(await issues.UpdateManyAsync(request.Items, ct));

    /// <summary>Move an issue on the board: change state and/or position between two neighbours.</summary>
    [HttpPost("{key}/move", Name = "moveIssue")]
    [NoAgentSurface(AgentSurface.Mcp, "Board ordering is a UI gesture; agents change state with update_issues.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [WorkspaceRole(WorkspaceRole.Member)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IssueSummary>> Move(string key, MoveIssueRequest request, CancellationToken ct) =>
        this.ToResult(await issues.MoveAsync(key, request, ct));

    /// <summary>Relate an issue to another: blocks, blocked by, relates, duplicates, duplicated by.</summary>
    [HttpPost("{key}/relations", Name = "addIssueRelation")]
    [WorkspaceRole(WorkspaceRole.Member)]
    [ProducesResponseType<IssueRelationResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<IssueRelationResponse>> AddRelation(string key, AddRelationRequest request, CancellationToken ct) =>
        this.ToResult(await issues.AddRelationAsync(key, request, ct), StatusCodes.Status201Created);

    /// <summary>Remove a relation.</summary>
    [HttpDelete("{key}/relations/{relationId:guid}", Name = "removeIssueRelation")]
    [WorkspaceRole(WorkspaceRole.Member)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveRelation(string key, Guid relationId, CancellationToken ct) =>
        await issues.RemoveRelationAsync(key, relationId, ct) is { } error ? this.ToProblem(error) : NoContent();
}

/// <summary>Workspace labels. Labels are created by using them on an issue.</summary>
[ApiController]
[Route("api/v1/workspaces/{workspace}/labels")]
public sealed class LabelsController(LabelService labels) : ControllerBase
{
    /// <summary>List labels with usage counts.</summary>
    [HttpGet(Name = "listLabels")]
    public Task<IReadOnlyList<LabelResponse>> List(CancellationToken ct) => labels.ListAsync(ct);

    /// <summary>Rename or recolour a label.</summary>
    [HttpPatch("{name}", Name = "updateLabel")]
    [NoAgentSurface(AgentSurface.Mcp, "Label presentation (name, colour) is a human concern.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [WorkspaceRole(WorkspaceRole.Member)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<LabelResponse>> Update(string name, UpdateLabelRequest request, CancellationToken ct) =>
        this.ToResult(await labels.UpdateAsync(name, request, ct));
}

internal static class IssueResults
{
    public static ActionResult<T> ToResult<T>(this ControllerBase controller, IssueResult<T> result,
        int successStatus = StatusCodes.Status200OK) =>
        result.Error is { } error ? controller.ToProblem(error)
        : successStatus == StatusCodes.Status200OK ? new OkObjectResult(result.Value)
        : controller.StatusCode(successStatus, result.Value);

    public static ObjectResult ToProblem(this ControllerBase controller, IssueError error)
    {
        var problem = controller.Problem(StatusOf(error), error.Code, error.Detail);
        if (error.Deletion is { } deletion)
        {
            ((ProblemDetails)problem.Value!).Extensions["deletion"] = deletion;
        }

        if (error.DescriptionChange is { } change)
        {
            ((ProblemDetails)problem.Value!).Extensions["descriptionChange"] = change;
        }

        return problem;
    }

    private static int StatusOf(IssueError error) =>
        error.Code switch
        {
            "issue_not_found" or "version_not_found" or "decision_not_found" or "label_not_found" or "relation_not_found" or "sprint_not_found"
                or "milestone_not_found" or "comment_not_found" or "attachment_not_found"
                or "meeting_not_found" or "proposal_not_found" or "export_not_found"
                or "import_not_found" or "run_not_found" or "conflict_not_found" or "time_entry_not_found"
                or "ai_connection_not_found" or "ai_route_not_found"
                or "voice_report_not_found" or "voice_report_no_audio" or "voice_report_no_text"
                or "feedback_key_not_found" or "feedback_report_not_found" or "feedback_notify_target_not_found" => StatusCodes.Status404NotFound,
            "relation_exists" or "issue_conflict" or "description_changed" or "decision_changed" or "decision_decided" or "decision_not_decided" or "decision_replaced"
                or "finding_resolved" or "finding_not_resolved" or "finding_submitted"
                or "issue_has_sub_issues" or "issue_has_time" or "issue_in_closed_sprint" or "label_taken" or "sprint_already_active" or "sprint_not_active" or "sprint_not_planned" or "sprint_not_empty"
                or "no_next_sprint" or "upload_missing" or "meeting_ended" or "meeting_not_live" or "proposal_not_pending"
                or "proposal_not_applied" or "changed_since_applied" or "meeting_budget_spent" or "meeting_time_limit"
                or "import_closed" or "import_busy" or "import_has_records" or "conflict_resolved" or "no_snapshot" or "no_mapping"
                or "time_locked" or "day_full" or "time_registration_off" or "ai_connection_rejected"
                or "key_storage_not_configured" or "ai_budget_spent" or "ai_daily_limit" or "voice_report_closed"
                or "feedback_key_revoked" or "feedback_agent_unavailable"
                or "feedback_notify_exists" or "feedback_notify_full" or "feedback_notify_confirmed"
                => StatusCodes.Status409Conflict,
            "not_issue_creator" or "not_comment_author" or "not_uploader" or "full_auto_disabled" or "not_your_entry" or "insufficient_role" or "not_a_person" or "decision_not_human"
                or "voice_reports_off"
                => StatusCodes.Status403Forbidden,
            "voice_report_limit" or "feedback_notify_limit" => StatusCodes.Status429TooManyRequests,
            "attachments_unavailable" or "transcription_unavailable" or "meeting_agent_unavailable" or "exports_unavailable"
                or "imports_unavailable" or "voice_reports_unavailable" or "feedback_notify_unavailable"
                => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status400BadRequest,
        };
}
