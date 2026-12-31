using System.ComponentModel.DataAnnotations;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Decisions;
using Kupro.Api.Features.Issues;

namespace Kupro.Api.Features.Comments;

/// <param name="Body">What goes wrong if the issue is built as written, and what you checked. Markdown.</param>
/// <param name="Quote">The words it is about, copied from the version you reviewed or from the decision. Leave out when it is about something missing.</param>
/// <param name="Decision">The decision it is about: <c>D1</c>.</param>
/// <param name="Code">The code it is about.</param>
/// <param name="Blocking">The issue shouldn't be built before this is dealt with. It is shown, and stops nothing.</param>
public sealed record FindingRequest(
    [Required, StringLength(ReviewRules.MaxBody)] string Body,
    [StringLength(ReviewRules.MaxQuote)] string? Quote = null,
    [StringLength(12)] string? Decision = null,
    [MaxLength(DecisionRules.MaxCode)] IReadOnlyList<CodeReference>? Code = null,
    bool Blocking = false);

/// <param name="Version">The description's version you read. Quotes are checked against its text.</param>
/// <param name="Summary">What you checked and what you make of it. Markdown.</param>
/// <param name="Findings">Up to fifty. None is a fine result.</param>
public sealed record SubmitReviewRequest(
    [Range(1, int.MaxValue)] int Version,
    [Required, StringLength(ReviewRules.MaxBody)] string Summary,
    [MaxLength(ReviewRules.MaxFindings)] IReadOnlyList<FindingRequest>? Findings = null);

/// <param name="Reply">What was done about it, or why nothing was.</param>
public sealed record ResolveFindingRequest([StringLength(ReviewRules.MaxReply)] string? Reply = null);

/// <summary>What makes a comment a review's finding (task 091 D3).</summary>
/// <param name="Review">The review it is from.</param>
/// <param name="Quote">The words it is about.</param>
/// <param name="Decision">The decision it is about: <c>D1</c>.</param>
/// <param name="Code">The code it is about.</param>
/// <param name="Blocking">The reviewer wants it dealt with before the issue is built.</param>
/// <param name="Outdated">The quoted words are no longer in the description or the decision, so it may be dealt with. Not the same as resolved.</param>
/// <param name="Resolved">Null while it is open.</param>
public sealed record Finding(
    Guid Review, string? Quote, string? Decision, IReadOnlyList<CodeReferenceResponse> Code, bool Blocking, bool Outdated, FindingResolution? Resolved);

/// <param name="By">Who resolved it.</param>
/// <param name="Via">Where from.</param>
/// <param name="At">When.</param>
/// <param name="Reply">What was done about it, or why nothing was.</param>
public sealed record FindingResolution(MemberRef By, Surface Via, DateTimeOffset At, string? Reply);

/// <param name="Version">The latest version anyone reviewed. Lower than the issue's own means it has changed since.</param>
/// <param name="Findings">Findings nobody has resolved, outdated ones included.</param>
/// <param name="Blocking">How many of those are blocking.</param>
public sealed record ReviewBrief(int Version, int Findings, int Blocking);

/// <param name="Key">The issue's key.</param>
/// <param name="Version">The description's version in the document: send it with the review.</param>
/// <param name="Markdown">Everything a reviewer needs, as one document.</param>
public sealed record ReviewDocumentResponse(string Key, int Version, string Markdown);

/// <param name="Id">The review's id.</param>
/// <param name="Key">The issue's key.</param>
/// <param name="Version">The version that was reviewed.</param>
/// <param name="CurrentVersion">The version the issue is at.</param>
/// <param name="Summary">What was checked, and what the reviewer makes of it.</param>
/// <param name="Findings">The findings as comments, in the order sent.</param>
public sealed record SubmittedReview(
    Guid Id, string Key, int Version, int CurrentVersion, string Summary, IReadOnlyList<CommentResponse> Findings);
