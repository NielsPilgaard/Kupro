using System.ComponentModel.DataAnnotations;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Issues;

namespace Kupro.Api.Features.Decisions;

/// <param name="Title">The option in a few words.</param>
/// <param name="Gives">What it gives this system.</param>
/// <param name="Costs">What it costs this system.</param>
public sealed record DecisionOption(
    [Required, StringLength(DecisionRules.MaxTitle)] string Title,
    [Required, StringLength(DecisionRules.MaxText)] string Gives,
    [Required, StringLength(DecisionRules.MaxText)] string Costs);

/// <param name="Option">Letter of the proposed option: A is the first.</param>
/// <param name="Reason">Why that one.</param>
public sealed record DecisionProposal(
    [Required, StringLength(1)] string Option,
    [Required, StringLength(DecisionRules.MaxText)] string Reason);

/// <param name="Question">One question, so it has one answer.</param>
/// <param name="WhyItMatters">What goes wrong with the wrong pick.</param>
/// <param name="Options">Two to ten. They get the letters A, B, C in this order.</param>
/// <param name="Proposal">The option you would pick, and why.</param>
/// <param name="RevisitIf">What would change the answer.</param>
/// <param name="Code">The code the decision is about.</param>
/// <param name="Replaces">An earlier decision this one takes the place of once a person decides it: <c>D1</c> on the same
/// issue, or <c>KUP-12 D1</c>.</param>
public sealed record ProposeDecisionRequest(
    [Required, StringLength(DecisionRules.MaxQuestion)] string Question,
    [Required, StringLength(DecisionRules.MaxText)] string WhyItMatters,
    [Required, MinLength(DecisionRules.MinOptions), MaxLength(DecisionRules.MaxOptions)] IReadOnlyList<DecisionOption> Options,
    [Required] DecisionProposal Proposal,
    [StringLength(DecisionRules.MaxText)] string? RevisitIf = null,
    [MaxLength(DecisionRules.MaxCode)] IReadOnlyList<CodeReference>? Code = null,
    [StringLength(IssueKeys.MaxLength + 12)] string? Replaces = null);

/// <param name="Items">One to twenty decisions, all or nothing.</param>
public sealed record ProposeDecisionsRequest(
    [Required, MinLength(1), MaxLength(DecisionRules.MaxProposed)] IReadOnlyList<ProposeDecisionRequest> Items);

/// <summary>
/// Only the fields you set change. A new question or new options reopen a decided one, so an outcome always belongs to
/// what was on the table.
/// </summary>
/// <param name="Question">New question.</param>
/// <param name="WhyItMatters">New text.</param>
/// <param name="Options">All the options, not only the changed ones. Send <c>proposal</c> with them, since the letters may move.</param>
/// <param name="Proposal">New proposal.</param>
/// <param name="RevisitIf">New text; empty removes it.</param>
/// <param name="Code">All the code references; an empty list removes them.</param>
/// <param name="IfVersion">The decision's <c>version</c> you read. Refused with <c>decision_changed</c> if its question or options have changed since.</param>
public sealed record UpdateDecisionRequest(
    [StringLength(DecisionRules.MaxQuestion)] string? Question = null,
    [StringLength(DecisionRules.MaxText)] string? WhyItMatters = null,
    [MinLength(DecisionRules.MinOptions), MaxLength(DecisionRules.MaxOptions)] IReadOnlyList<DecisionOption>? Options = null,
    DecisionProposal? Proposal = null,
    [StringLength(DecisionRules.MaxText)] string? RevisitIf = null,
    [MaxLength(DecisionRules.MaxCode)] IReadOnlyList<CodeReference>? Code = null,
    [Range(1, int.MaxValue)] int? IfVersion = null);

/// <param name="Reason">Why. Required, since the reason is what a later reader needs.</param>
/// <param name="Option">Letter of the picked option. Send this or <c>text</c>.</param>
/// <param name="Text">An outcome that is none of the options.</param>
/// <param name="IfVersion">The decision's <c>version</c> the person decided on. Refused with <c>decision_changed</c> if its question or options have changed since.</param>
public sealed record DecideRequest(
    [Required, StringLength(DecisionRules.MaxText)] string Reason,
    [StringLength(1)] string? Option = null,
    [StringLength(DecisionRules.MaxText)] string? Text = null,
    [Range(1, int.MaxValue)] int? IfVersion = null);

/// <param name="Letter">A for the first.</param>
public sealed record DecisionOptionResponse(string Letter, string Title, string Gives, string Costs);

/// <param name="Option">The picked option's letter; null for free text.</param>
/// <param name="Text">The picked option's title, or the free text.</param>
/// <param name="Reason">Why.</param>
/// <param name="By">Who decided. Always a person, unless an import couldn't tell who.</param>
/// <param name="Via">Where from: <c>mcp</c> means their agent recorded what they said.</param>
/// <param name="At">When.</param>
public sealed record DecisionOutcome(string? Option, string Text, string Reason, MemberRef By, Surface Via, DateTimeOffset At);

/// <summary>An outcome that no longer holds, from before the decision was reopened. The letter is from the options it had then.</summary>
public sealed record EarlierDecisionOutcome(DecisionOutcome Outcome, MemberRef ReopenedBy, DateTimeOffset ReopenedAt);

/// <param name="Key">The issue's key. Cite a decision as <c>KUP-12 D1</c>.</param>
/// <param name="Number"><c>D1</c>, per issue and never reused.</param>
/// <param name="Version">Goes up when the question or the options change. Send it as <c>ifVersion</c>.</param>
/// <param name="Outcome">Null while open.</param>
/// <param name="Replaces">The decision this one takes the place of once decided, as <c>KUP-12 D1</c>.</param>
/// <param name="ReplacedBy">The decision that took this one's place.</param>
/// <param name="Earlier">Outcomes from before it was reopened, oldest first.</param>
public sealed record DecisionResponse(
    string Key,
    string Number,
    DecisionState State,
    int Version,
    string Question,
    string WhyItMatters,
    IReadOnlyList<DecisionOptionResponse> Options,
    DecisionProposal Proposal,
    DecisionOutcome? Outcome,
    string? RevisitIf,
    IReadOnlyList<CodeReferenceResponse> Code,
    string? Replaces,
    string? ReplacedBy,
    IReadOnlyList<EarlierDecisionOutcome> Earlier,
    MemberRef CreatedBy,
    Surface Via,
    DateTimeOffset CreatedAt);

/// <summary>What a builder needs of a decision; its options come with the full one.</summary>
/// <param name="Number"><c>D1</c>.</param>
/// <param name="State">Only a decided one can be built on.</param>
/// <param name="Version">Goes up when the question or the options change.</param>
/// <param name="Question">The question.</param>
/// <param name="Outcome">What was decided; null while open.</param>
/// <param name="Reason">Why it was decided.</param>
/// <param name="ReplacedBy">The decision that took its place, as <c>KUP-12 D1</c>.</param>
public sealed record DecisionBrief(string Number, DecisionState State, int Version, string Question, string? Outcome, string? Reason, string? ReplacedBy);
