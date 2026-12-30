using System.Text.Json;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NpgsqlTypes;

namespace Kupro.Api.Features.Decisions;

public enum DecisionState
{
    /// <summary>Waits for a person.</summary>
    Open,
    Decided,

    /// <summary>A decision made later took its place.</summary>
    Replaced,
}

/// <summary>
/// A question on an issue with its options, a proposal and, once a person has decided, an outcome (task 091, ADR-008).
/// The state isn't stored: it is decided when it has an outcome, and replaced when a decided one says it replaces it.
/// </summary>
public sealed class Decision : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid IssueId { get; set; }

    /// <summary>From 1 per issue, never reused; shown as <c>D1</c>.</summary>
    public int Number { get; set; }

    /// <summary>Counts the changes to the question and the options, from 1: what an outcome depends on.</summary>
    public int Version { get; set; } = 1;

    public required string Question { get; set; }
    public required string WhyItMatters { get; set; }
    public required IReadOnlyList<DecisionOption> Options { get; set; }

    /// <summary>The proposed option's letter.</summary>
    public required string ProposedOption { get; set; }
    public required string ProposalReason { get; set; }
    public string? RevisitIf { get; set; }
    public IReadOnlyList<CodeReference> Code { get; set; } = [];

    /// <summary>The decision this one takes the place of once it is decided.</summary>
    public Guid? ReplacesId { get; set; }

    public Guid CreatedById { get; set; }
    public Surface Via { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The picked option's letter; null for an outcome in free text. All the outcome's fields are null while open.</summary>
    public string? OutcomeOption { get; set; }

    /// <summary>The picked option's title, or the free text.</summary>
    public string? OutcomeText { get; set; }
    public string? OutcomeReason { get; set; }
    public Guid? DecidedById { get; set; }
    public Surface? DecidedVia { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
}

/// <summary>An outcome from before its decision was reopened. A row, not JSON on the decision, so member merges reach it.</summary>
public sealed class EarlierOutcome : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid DecisionId { get; set; }
    public string? Option { get; set; }
    public required string Text { get; set; }
    public required string Reason { get; set; }
    public Guid DecidedById { get; set; }
    public Surface DecidedVia { get; set; }
    public DateTimeOffset DecidedAt { get; set; }
    public Guid ReopenedById { get; set; }
    public DateTimeOffset ReopenedAt { get; set; }
}

internal sealed class DecisionConfiguration : IEntityTypeConfiguration<Decision>
{
    /// <summary>Name of the stored <c>tsvector</c> column, for <c>EF.Property</c>.</summary>
    public const string SearchVector = "SearchVector";

    private const string Texts = "question || ' ' || why_it_matters || ' ' || proposal_reason || ' ' || coalesce(outcome_text, '') || ' ' "
        + "|| coalesce(outcome_reason, '') || ' ' || coalesce(revisit_if, '')";

    public void Configure(EntityTypeBuilder<Decision> builder)
    {
        builder.HasOne<Issue>().WithMany().HasWorkspaceForeignKey(d => d.IssueId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Decision>().WithMany().HasWorkspaceForeignKey(d => d.ReplacesId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Member>().WithMany().HasWorkspaceForeignKey(d => d.CreatedById).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Member>().WithMany().HasWorkspaceForeignKey(d => d.DecidedById).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(d => new { d.IssueId, d.Number }).IsUnique();

        builder.Property(d => d.Question).HasMaxLength(DecisionRules.MaxQuestion);
        builder.Property(d => d.WhyItMatters).HasMaxLength(DecisionRules.MaxText);
        builder.Property(d => d.ProposedOption).HasMaxLength(1);
        builder.Property(d => d.ProposalReason).HasMaxLength(DecisionRules.MaxText);
        builder.Property(d => d.RevisitIf).HasMaxLength(DecisionRules.MaxText);
        builder.Property(d => d.OutcomeOption).HasMaxLength(1);
        builder.Property(d => d.OutcomeText).HasMaxLength(DecisionRules.MaxText);
        builder.Property(d => d.OutcomeReason).HasMaxLength(DecisionRules.MaxText);
        builder.Property(d => d.Via).HasConversion<string>().HasMaxLength(8);
        builder.Property(d => d.DecidedVia).HasConversion<string>().HasMaxLength(8);
        JsonList(builder.Property(d => d.Options));
        JsonList(builder.Property(d => d.Code));

        // English and Danish both, like an issue's (task 009).
        builder.Property<NpgsqlTsVector>(SearchVector).HasComputedColumnSql(
            $"to_tsvector('english', {Texts}) || to_tsvector('danish', {Texts}) || "
            + "jsonb_to_tsvector('english', options, '[\"string\"]') || jsonb_to_tsvector('danish', options, '[\"string\"]')",
            stored: true);
        builder.HasIndex(SearchVector).HasMethod("GIN");
    }

    private static void JsonList<T>(PropertyBuilder<IReadOnlyList<T>> property) where T : notnull =>
        property.HasColumnType("jsonb").HasConversion(
            list => JsonSerializer.Serialize(list, JsonSerializerOptions.Web),
            json => JsonSerializer.Deserialize<List<T>>(json, JsonSerializerOptions.Web)!,
            new ValueComparer<IReadOnlyList<T>>((a, b) => a!.SequenceEqual(b!), list => list.Aggregate(0, HashCode.Combine), list => list.ToList()));
}

internal sealed class EarlierOutcomeConfiguration : IEntityTypeConfiguration<EarlierOutcome>
{
    public void Configure(EntityTypeBuilder<EarlierOutcome> builder)
    {
        builder.HasOne<Decision>().WithMany().HasWorkspaceForeignKey(o => o.DecisionId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Member>().WithMany().HasWorkspaceForeignKey(o => o.DecidedById).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Member>().WithMany().HasWorkspaceForeignKey(o => o.ReopenedById).OnDelete(DeleteBehavior.Restrict);
        builder.Property(o => o.Option).HasMaxLength(1);
        builder.Property(o => o.Text).HasMaxLength(DecisionRules.MaxText);
        builder.Property(o => o.Reason).HasMaxLength(DecisionRules.MaxText);
        builder.Property(o => o.DecidedVia).HasConversion<string>().HasMaxLength(8);
    }
}
