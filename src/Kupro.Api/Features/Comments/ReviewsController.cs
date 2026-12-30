using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.AspNetCore.Mvc;

namespace Kupro.Api.Features.Comments;

/// <summary>Reviews of an issue (task 091). The summary and the findings are comments, so they are in its activity too.</summary>
[ApiController]
[Route("api/v1/workspaces/{workspace}")]
public sealed class ReviewsController(ReviewService reviews) : ControllerBase
{
    /// <summary>
    /// What a reviewer needs, as one Markdown document: the description with its version, the decisions with their options,
    /// the unresolved findings, and the titles of the parent, children and relations.
    /// </summary>
    /// <param name="key">Issue key.</param>
    /// <param name="since">A version you have read: also shows what changed since.</param>
    /// <param name="ct">Cancellation token.</param>
    [HttpGet("issues/{key}/review", Name = "getReview")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ReviewDocumentResponse>> Get(string key, [FromQuery] int? since = null, CancellationToken ct = default) =>
        this.ToResult(await reviews.ReadAsync(key, since, ct));

    /// <summary>
    /// Hand in a review: a summary and up to fifty findings, all or nothing. A quote that isn't in the version you name is
    /// refused with <c>quote_not_found</c>. Guests may review, as they may comment.
    /// </summary>
    [HttpPost("issues/{key}/review", Name = "submitReview")]
    [WorkspaceRole(WorkspaceRole.Guest)]
    [ProducesResponseType<SubmittedReview>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SubmittedReview>> Submit(string key, SubmitReviewRequest request, CancellationToken ct) =>
        this.ToResult(await reviews.SubmitAsync(key, request, ct), StatusCodes.Status201Created);

    /// <summary>Resolve a review's finding, with a reply if you like.</summary>
    /// <param name="id">The finding's comment id.</param>
    /// <param name="request">The reply.</param>
    /// <param name="ct">Cancellation token.</param>
    [HttpPut("comments/{id:guid}/resolution", Name = "resolveFinding")]
    [WorkspaceRole(WorkspaceRole.Member)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CommentResponse>> Resolve(Guid id, ResolveFindingRequest request, CancellationToken ct) =>
        this.ToResult(await reviews.ResolveAsync(id, request.Reply, ct));

    /// <summary>Reopen a resolved finding. The reply goes.</summary>
    /// <param name="id">The finding's comment id.</param>
    /// <param name="ct">Cancellation token.</param>
    [HttpDelete("comments/{id:guid}/resolution", Name = "reopenFinding")]
    [WorkspaceRole(WorkspaceRole.Member)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CommentResponse>> Reopen(Guid id, CancellationToken ct) =>
        this.ToResult(await reviews.ReopenAsync(id, ct));
}
