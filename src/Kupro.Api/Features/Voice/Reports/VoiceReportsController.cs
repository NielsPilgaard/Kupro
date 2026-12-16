using System.ComponentModel.DataAnnotations;
using Kupro.Api.Auth;
using Kupro.Api.Common;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Operators;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kupro.Api.Features.Voice.Reports;

/// <summary>Sending Kupro a voice command that went wrong (task 059). Only with the person's yes to that one recording.</summary>
[ApiController]
[Route("api/v1/workspaces/{workspace}/voice/reports")]
public sealed class VoiceReportsController(VoiceReportService reports, WorkspaceContext context) : ControllerBase
{
    /// <summary>The audio is base64 in the JSON, a third larger than its bytes.</summary>
    private const long MaxBody = (VoiceReportAudio.MaxBytes * 4L / 3) + (64 * 1024);

    /// <summary>
    /// Send one failed voice command to Kupro's team, after showing the person the consent text and getting their yes to
    /// this one. Deleted within 30 days. 403 <c>voice_reports_off</c> when the server or the workspace has reports off.
    /// </summary>
    [HttpPost(Name = "createVoiceReport")]
    [WorkspaceRole(WorkspaceRole.Member)]
    [PeopleOnly]
    [RequestSizeLimit(MaxBody)]
    [NoAgentSurface(AgentSurface.Mcp, "Sending a recording needs the person's own consent; an agent can't give it.")]
    [ProducesResponseType<MyVoiceReport>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<MyVoiceReport>> Create(CreateVoiceReportRequest request, CancellationToken ct) =>
        this.ToResult(await reports.CreateAsync(context, request, ct), StatusCodes.Status201Created);
}

/// <summary>The voice reports you sent, in every workspace. Yours alone: no Owner, agent or workspace-limited token reaches them.</summary>
[ApiController]
[Route("api/v1/me/voice-reports")]
[Authorize(Policy = AuthExtensions.Policies.Human)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class MyVoiceReportsController(VoiceReportService reports) : ControllerBase
{
    private const string NoMcp = "Recordings and words a person sent to Kupro's team: not for an agent, whose model may run anywhere.";

    /// <summary>Voice reports you sent, newest first, with the day each is gone by.</summary>
    /// <param name="limit">Page size 1-200, default 50.</param>
    /// <param name="cursor">nextCursor from the previous page.</param>
    [HttpGet(Name = "listMyVoiceReports")]
    [NoAgentSurface(AgentSurface.Mcp, NoMcp)]
    public Task<MyVoiceReportPage> List(
        [FromQuery, Range(1, OperatorService.MaxLimit)] int? limit, [FromQuery, StringLength(20)] string? cursor, CancellationToken ct) =>
        reports.ListMineAsync(User.GetUserId(), limit, cursor, ct);

    /// <summary>One report you sent, with everything that was sent in it.</summary>
    [HttpGet("{id:guid}", Name = "getMyVoiceReport")]
    [NoAgentSurface(AgentSurface.Mcp, NoMcp)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MyVoiceReportDetail>> Get(Guid id, CancellationToken ct) =>
        this.ToResult(await reports.GetMineAsync(User.GetUserId(), id, ct));

    /// <summary>The recording in a report you sent, as WAV.</summary>
    [HttpGet("{id:guid}/audio", Name = "getMyVoiceReportAudio")]
    [NoAgentSurface(AgentSurface.Mcp, NoMcp)]
    [Produces(VoiceReportAudio.ContentType)]
    [ProducesResponseType<FileStreamResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Audio(Guid id, CancellationToken ct) =>
        this.ToAudio(await reports.GetMyAudioAsync(User.GetUserId(), id, ct));

    /// <summary>Delete a report you sent: the recording and the text are gone at once. This withdraws your consent. 503 while object storage is off.</summary>
    [HttpDelete("{id:guid}", Name = "deleteMyVoiceReport")]
    [NoAgentSurface(AgentSurface.Mcp, NoMcp)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
        await reports.DeleteMineAsync(User.GetUserId(), id, ct) is { } error ? this.ToProblem(error) : NoContent();
}

/// <summary>
/// The operators' review of voice reports (task 059). Kupro's staff only, and the one place the backoffice shows what
/// people said (ADR-013), so every opening, listening and change is in the operator log.
/// </summary>
[ApiController]
[Route("api/v1/operator/voice-reports")]
[Operator]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class OperatorVoiceReportsController(VoiceReportService reports) : ControllerBase
{
    private const string NoMcp = "What people said stays with Kupro's staff: an operator's agent may run on a model outside the EU. It gets the counts.";

    /// <summary>Voice reports to review: metadata only, unreviewed first, the one that is deleted first on top.</summary>
    /// <param name="trigger">Only this kind of failure.</param>
    /// <param name="language">Spoken language: en or da.</param>
    /// <param name="status">new, fixing or closed.</param>
    /// <param name="limit">Page size 1-200, default 50.</param>
    /// <param name="cursor">nextCursor from the previous page.</param>
    [HttpGet(Name = "listOperatorVoiceReports")]
    [NoAgentSurface(AgentSurface.Mcp, NoMcp)]
    public Task<OperatorVoiceReportPage> List(
        [FromQuery] VoiceReportTrigger? trigger, [FromQuery, AllowedValues("en", "da", null)] string? language,
        [FromQuery] VoiceReportStatus? status, [FromQuery, Range(1, OperatorService.MaxLimit)] int? limit,
        [FromQuery, StringLength(20)] string? cursor, CancellationToken ct) =>
        reports.ListAsync(User.GetUserId(), trigger, language, status, limit, cursor, ct);

    /// <summary>How many voice reports wait, are being worked on and are closed, and the days the oldest unreviewed one has left.</summary>
    [HttpGet("summary", Name = "getOperatorVoiceReportSummary")]
    public Task<OperatorVoiceReportSummary> Summary(CancellationToken ct) => reports.SummaryAsync(ct);

    /// <summary>Open one report: what was heard, understood and noted. Logged.</summary>
    [HttpGet("{id:guid}", Name = "getOperatorVoiceReport")]
    [NoAgentSurface(AgentSurface.Mcp, NoMcp)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<OperatorVoiceReportDetail>> Get(Guid id, CancellationToken ct) =>
        this.ToResult(await reports.OpenAsync(User.GetUserId(), id, ct));

    /// <summary>Listen to a report's recording, as WAV. Logged.</summary>
    [HttpGet("{id:guid}/audio", Name = "getOperatorVoiceReportAudio")]
    [NoAgentSurface(AgentSurface.Mcp, NoMcp)]
    [Produces(VoiceReportAudio.ContentType)]
    [ProducesResponseType<FileStreamResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Audio(Guid id, CancellationToken ct) =>
        this.ToAudio(await reports.ListenAsync(User.GetUserId(), id, ct));

    /// <summary>Change a report's status, corpus mark or note. <c>closed</c> deletes the recording and the text at once (503 while object storage is off). Logged.</summary>
    [HttpPatch("{id:guid}", Name = "updateOperatorVoiceReport")]
    [NoAgentSurface(AgentSurface.Mcp, NoMcp)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<OperatorVoiceReport>> Update(Guid id, UpdateVoiceReportRequest request, CancellationToken ct) =>
        this.ToResult(await reports.UpdateAsync(User.GetUserId(), id, request, ct));

    /// <summary>Delete a report that can't be used, such as one where someone else is heard. Logged. 503 while object storage is off.</summary>
    [HttpDelete("{id:guid}", Name = "deleteOperatorVoiceReport")]
    [NoAgentSurface(AgentSurface.Mcp, NoMcp)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
        await reports.DeleteAsync(User.GetUserId(), id, ct) is { } error ? this.ToProblem(error) : NoContent();
}

internal static class VoiceReportResults
{
    public static IActionResult ToAudio(this ControllerBase controller, IssueResult<Stream> result) =>
        result.Error is { } error ? controller.ToProblem(error) : controller.File(result.Value!, VoiceReportAudio.ContentType);
}
