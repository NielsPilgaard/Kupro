using System.ComponentModel.DataAnnotations;
using Kupro.Api.Features.Issues;

namespace Kupro.Api.Features.Meetings;

/// <param name="Project">Project key; proposals target this project's issues.</param>
/// <param name="Type">Kind of meeting; helps the agent read intent.</param>
/// <param name="Mode">Default: the workspace's default mode. Full auto needs an admin to enable it first.</param>
/// <param name="Language">Spoken language: <c>en</c> or <c>da</c>.</param>
public sealed record StartMeetingRequest(
    [Required, StringLength(10)] string Project,
    MeetingType Type = MeetingType.Standup,
    MeetingMode? Mode = null,
    [Required, RegularExpression("^(en|da)$")] string Language = "en");

/// <param name="State">Pause, resume (<c>live</c>) or end the meeting. Ended is final.</param>
/// <param name="Mode">Switch between suggest and full auto.</param>
public sealed record UpdateMeetingRequest(MeetingState? State = null, MeetingMode? Mode = null);

/// <param name="Text">What was said, one utterance or a few sentences.</param>
public sealed record TranscriptRequest([Required, StringLength(4000, MinimumLength = 1)] string Text);

/// <param name="Pending">Proposals still waiting for a decision, including ones that need an issue picked.</param>
public sealed record MeetingCounts(int Pending, int Applied, int Rejected, int Undone);

/// <param name="CanTranscribe">A speech-to-text model is set up for the meeting's language, so browsers can send audio.</param>
public sealed record MeetingResponse(
    Guid Id,
    string Project,
    MeetingType Type,
    MeetingMode Mode,
    string Language,
    MeetingState State,
    MemberRef StartedBy,
    MemberRef Agent,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    MeetingCounts Counts,
    bool CanTranscribe);

public sealed record TranscriptSegmentResponse(Guid Id, MemberRef Speaker, string Text, DateTimeOffset At);

/// <summary>A proposed ticket action and its diff.</summary>
/// <param name="Issue">Target issue; null when the reference was ambiguous (see <c>Candidates</c>) or for a new issue.</param>
/// <param name="Candidates">Issues a vague reference matched; approving needs one picked.</param>
/// <param name="Value">Canonical new value: state name, sprint id, member id, hours, comment text or title.</param>
/// <param name="ValueDisplay">The new value as people read it (sprint and member names).</param>
/// <param name="BeforeDisplay">The current value as people read it.</param>
/// <param name="Snippet">Transcript words that triggered the proposal.</param>
/// <param name="Confidence">0–1. Full auto applies only confident proposals.</param>
/// <param name="NeedsIssue">True while no single issue is chosen.</param>
public sealed record ProposalResponse(
    Guid Id,
    Guid MeetingId,
    IssueRef? Issue,
    IReadOnlyList<IssueRef> Candidates,
    ProposalOperation Operation,
    string? Value,
    string? ValueDisplay,
    string? Before,
    string? BeforeDisplay,
    string? Snippet,
    double Confidence,
    ProposalStatus Status,
    bool NeedsIssue,
    bool Edited,
    bool AutoApplied,
    MemberRef? ReviewedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? AppliedAt);

public enum ExtractorKind
{
    /// <summary>The language model read the utterance.</summary>
    Model,

    /// <summary>Keyword matching: no model is set up, the model failed, or the AI budget is used up (task 017).</summary>
    Keyword,
}

/// <summary>What a transcript chunk produced.</summary>
/// <param name="Text">The text added to the transcript (the transcription, for audio).</param>
/// <param name="Extractor">What turned it into proposals. <c>keyword</c> finds only clear commands.</param>
/// <param name="BudgetSpent">The workspace's meeting hours are used up (or the server-wide daily limit is reached), so
/// keyword matching was used.</param>
/// <param name="DailyLimit">With <paramref name="BudgetSpent"/>: the daily limit is the reason, so the model is back tomorrow.</param>
public sealed record TranscriptResult(string Text, IReadOnlyList<ProposalResponse> Proposals, ExtractorKind Extractor, bool BudgetSpent,
    bool DailyLimit = false);

public enum ReviewDecision
{
    Approve,
    Reject,

    /// <summary>Save a changed value or issue without applying.</summary>
    Edit,
}

/// <param name="Id">Proposal id.</param>
/// <param name="Decision">Approve applies the proposal (with any edit), reject discards it.</param>
/// <param name="Value">Changed value, e.g. another state, sprint id, member id or hours.</param>
/// <param name="Issue">Issue key; picks one of the candidates or retargets the proposal.</param>
public sealed record ProposalReview(
    Guid Id,
    ReviewDecision Decision,
    [StringLength(4000)] string? Value = null,
    [StringLength(IssueKeys.MaxLength)] string? Issue = null);

/// <param name="Items">Decisions, applied in order. To approve all of a ticket's proposals, list them all.</param>
public sealed record ReviewProposalsRequest([Required, MinLength(1), MaxLength(100)] IReadOnlyList<ProposalReview> Items);

/// <param name="Error">Why this decision failed; the proposal is unchanged.</param>
public sealed record ProposalReviewResult(ProposalResponse Proposal, IssueError? Error);

/// <summary>How suggest-mode proposals of one operation fared: the trust signal next to the full-auto toggle.</summary>
public sealed record OperationStats(ProposalOperation Operation, int Decided, int ApprovedUnchanged, int Edited, int Rejected);

/// <summary>Suggest-mode history of the proposals one model made.</summary>
/// <param name="Model">Null: keyword matching, or a proposal made before Kupro recorded the model.</param>
/// <param name="Tested">Kupro tested this model. False shows "Not tested by Kupro" next to the full-auto toggle.</param>
public sealed record ModelStats(string? Model, bool Tested, IReadOnlyList<OperationStats> Operations);

/// <summary>The model that turns what is said into proposals now: the workspace's own route for every language, or Kupro's.</summary>
/// <param name="Tested">False when it isn't a model Kupro tested (ADR-022): judge full auto by its own stats.</param>
public sealed record ProposalModelInfo(string Model, bool Tested);

/// <param name="FullAutoOperations">Operations full auto applies without approval.</param>
/// <param name="TranscriptRetentionDays">Days transcripts and snippets are kept; 0 means until the meeting ends.</param>
/// <param name="Stats">Suggest-mode history per operation, every model together.</param>
/// <param name="StatsByModel">The same history split by the model that made each proposal; only models with decisions.</param>
/// <param name="ProposalModel">Null when no model is set up and proposals come from keyword matching.</param>
/// <param name="ProposalModelByLanguage">Languages whose meetings propose with another model than <c>ProposalModel</c>.</param>
/// <param name="Usage">This month's meeting hours; null when the server sets no AI budget (self-hosted).</param>
public sealed record MeetingSettingsResponse(
    MeetingMode DefaultMode,
    bool FullAutoEnabled,
    IReadOnlyList<ProposalOperation> FullAutoOperations,
    int TranscriptRetentionDays,
    IReadOnlyList<OperationStats> Stats,
    IReadOnlyList<ModelStats> StatsByModel,
    ProposalModelInfo? ProposalModel,
    IReadOnlyDictionary<string, ProposalModelInfo> ProposalModelByLanguage,
    MeetingUsageResponse? Usage);

/// <param name="FullAutoEnabled">Allow full auto in this workspace.</param>
/// <param name="FullAutoOperations">Operations full auto may apply. Creating and renaming issues always wait for approval.</param>
/// <param name="TranscriptRetentionDays">Days to keep transcripts and snippets; 0 deletes them when the meeting ends.</param>
public sealed record UpdateMeetingSettingsRequest(
    MeetingMode? DefaultMode = null,
    bool? FullAutoEnabled = null,
    [MaxLength(7)] IReadOnlyList<ProposalOperation>? FullAutoOperations = null,
    [Range(0, 365)] int? TranscriptRetentionDays = null);
