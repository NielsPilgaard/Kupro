using System.ComponentModel.DataAnnotations;
using Kupro.Api.Auth;
using Kupro.Api.Common;
using Kupro.Api.Features.Operators;
using Microsoft.AspNetCore.Mvc;

namespace Kupro.Api.Features.Outbox;

/// <param name="Id">The message.</param>
/// <param name="Type">Which handler sends it, e.g. <c>email</c>.</param>
/// <param name="Kind">What it is, e.g. <c>beta-invite</c>.</param>
/// <param name="Target">Who it goes to: an email address.</param>
/// <param name="Summary">An email's subject.</param>
/// <param name="Failure">Why the last attempt failed: whether a retry can help.</param>
/// <param name="Error">The last error, cut short.</param>
/// <param name="Attempts">Attempts so far.</param>
/// <param name="CreatedAt">When it was written, with the change it is about.</param>
/// <param name="DeadAt">When Kupro gave up on it.</param>
/// <param name="DeletesAt">When it is deleted if nobody retries or deletes it: 30 days after it was written.</param>
public sealed record OutboxDeadMessage(
    Guid Id, string Type, string Kind, string Target, string Summary, OutboxFailure Failure, string? Error, int Attempts,
    DateTimeOffset CreatedAt, DateTimeOffset DeadAt, DateTimeOffset DeletesAt);

/// <param name="Items">This page, newest first.</param>
/// <param name="Total">Every given-up message, whatever the filter.</param>
/// <param name="Retrying">Messages that failed and are still being retried: not given up yet.</param>
/// <param name="NextCursor">Pass as <c>cursor</c> for the next page; null on the last.</param>
public sealed record OutboxDeadPage(IReadOnlyList<OutboxDeadMessage> Items, int Total, int Retrying, string? NextCursor);

/// <param name="Ids">Given-up messages, 1 to 100.</param>
public sealed record OutboxIdsRequest([Required, MinLength(1), MaxLength(OutboxService.MaxBatch)] Guid[] Ids);

/// <param name="Id">The message.</param>
/// <param name="Sent">Sent and deleted. Otherwise it stays given up, with the new error.</param>
/// <param name="Failure">Why it failed again.</param>
/// <param name="Error">The new error, cut short.</param>
public sealed record OutboxRetryOutcome(Guid Id, bool Sent, OutboxFailure? Failure, string? Error);

/// <param name="Items">One per message tried.</param>
/// <param name="Skipped">Ids not tried: not found, not given up, or being retried by someone else.</param>
public sealed record OutboxRetried(IReadOnlyList<OutboxRetryOutcome> Items, int Skipped);

/// <param name="Deleted">Messages deleted.</param>
/// <param name="Skipped">Ids not deleted: not found, not given up, or being retried right now.</param>
public sealed record OutboxDeleted(int Deleted, int Skipped);

/// <summary>
/// The operator's Outbox (ADR-025, task 044): messages Kupro gave up on after a day of retries, to retry or delete.
/// Kupro's staff only; metadata, never the message itself.
/// </summary>
[ApiController]
[Route("api/v1/operator/outbox")]
[Operator]
public sealed class OperatorOutboxController(OutboxService outbox) : ControllerBase
{
    /// <summary>Messages Kupro gave up on, newest first, and how many are still being retried. Deleted 30 days after they were written.</summary>
    /// <param name="failure">Only these: unavailable, rejected, unreadable or other.</param>
    /// <param name="limit">Page size 1-200, default 50.</param>
    /// <param name="cursor">nextCursor from the previous page.</param>
    [HttpGet(Name = "listOperatorOutbox")]
    public Task<OutboxDeadPage> List(
        [FromQuery] OutboxFailure? failure, [FromQuery, Range(1, OperatorService.MaxLimit)] int? limit,
        [FromQuery, StringLength(20)] string? cursor, CancellationToken ct) =>
        outbox.ListDeadAsync(failure, limit, cursor, ct);

    /// <summary>Send given-up messages now. A sent one is deleted; one that fails again stays, with the new error.</summary>
    [HttpPost("retry", Name = "retryOutboxMessages")]
    [NoAgentSurface(AgentSurface.Mcp, "Retrying emails real people: an operator decides, not an agent.")]
    public Task<OutboxRetried> Retry(OutboxIdsRequest request, CancellationToken ct) =>
        outbox.RetryAsync(User.GetUserId(), request.Ids, ct);

    /// <summary>Delete given-up messages: they are never sent, and nobody is told.</summary>
    [HttpPost("delete", Name = "deleteOutboxMessages")]
    [NoAgentSurface(AgentSurface.Mcp, "Deleting means a person never gets the email: an operator decides, not an agent.")]
    public Task<OutboxDeleted> Delete(OutboxIdsRequest request, CancellationToken ct) =>
        outbox.DeleteAsync(User.GetUserId(), request.Ids, ct);
}
