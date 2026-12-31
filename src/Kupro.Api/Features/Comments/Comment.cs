using System.ComponentModel.DataAnnotations;
using Kupro.Api.Data;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Decisions;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kupro.Api.Features.Comments;

/// <summary>Markdown comment on an issue (task 008). Only its author edits or deletes it.</summary>
public sealed class Comment : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid IssueId { get; set; }
    public Guid AuthorId { get; set; }
    public Surface Via { get; set; }
    public required string Body { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Set on edit; null for a comment never edited.</summary>
    public DateTimeOffset? EditedAt { get; set; }

    /// <summary>Meeting proposal that wrote this comment (task 015).</summary>
    public Guid? ProposalId { get; set; }

    /// <summary>
    /// The source's name for the author when an import authors the comment through its shared placeholder, so the
    /// skipped person's name isn't lost (ADR-019 People).
    /// </summary>
    public string? SourceAuthor { get; set; }

    /// <summary>The review this is a finding of (task 091). The fields below are set on a finding only.</summary>
    public Guid? ReviewId { get; set; }

    /// <summary>Whether the issue shouldn't be built before the finding is dealt with. Never null on a finding.</summary>
    public bool? Blocking { get; set; }

    /// <summary>The words a finding is about, from the reviewed version or from its decision.</summary>
    [MaxLength(ReviewRules.MaxQuote)]
    public string? Quote { get; set; }

    /// <summary>The decision a finding is about.</summary>
    public Guid? DecisionId { get; set; }
    public IReadOnlyList<CodeReference>? Code { get; set; }

    public Guid? ResolvedById { get; set; }
    [MaxLength(8)]
    public Surface? ResolvedVia { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    [MaxLength(ReviewRules.MaxReply)]
    public string? ResolvedReply { get; set; }
}

internal sealed class CommentConfiguration : IEntityTypeConfiguration<Comment>
{
    public void Configure(EntityTypeBuilder<Comment> builder)
    {
        builder.HasOne<Issue>().WithMany().HasWorkspaceForeignKey(c => c.IssueId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Member>().WithMany().HasWorkspaceForeignKey(c => c.AuthorId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(c => c.Via).HasConversion<string>().HasMaxLength(8);
        builder.HasOne<MeetingProposal>().WithMany().HasWorkspaceForeignKey(c => c.ProposalId).OnDelete(DeleteBehavior.SetNull);
        builder.Property(c => c.Body).HasMaxLength(CommentRequest.MaxBody);
        builder.Property(c => c.SourceAuthor).HasMaxLength(200);
        builder.HasOne<Review>().WithMany().HasWorkspaceForeignKey(c => c.ReviewId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Decision>().WithMany().HasWorkspaceForeignKey(c => c.DecisionId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Member>().WithMany().HasWorkspaceForeignKey(c => c.ResolvedById).OnDelete(DeleteBehavior.Restrict);
        builder.Property(c => c.ResolvedVia).HasConversion<string>();
        builder.Property(c => c.Code!).HasJsonList();
        builder.HasIndex(c => new { c.WorkspaceId, c.IssueId, c.CreatedAt });
    }
}

/// <param name="Body">Markdown. Images uploaded as attachments are referenced as <c>![name](attachment:ID)</c>.</param>
public sealed record CommentRequest([Required, StringLength(CommentRequest.MaxBody, MinimumLength = 1)] string Body)
{
    public const int MaxBody = 20_000;
}

/// <param name="ReviewedVersion">Set on a review's finding: the description's version that was reviewed.</param>
/// <param name="Finding">Set when the comment is a review's finding.</param>
public sealed record CommentResponse(
    Guid Id, string IssueKey, MemberRef Author, Surface Via, string Body, DateTimeOffset CreatedAt, DateTimeOffset? EditedAt,
    int? ReviewedVersion = null, Finding? Finding = null);
