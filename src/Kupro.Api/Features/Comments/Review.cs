using System.ComponentModel.DataAnnotations;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kupro.Api.Features.Comments;

/// <summary>
/// That somebody reviewed one version of an issue's description, and what they made of it (task 091 D3). Its findings are
/// the comments that point at it. Nobody changes or deletes it: it goes with its issue.
/// </summary>
public sealed class Review : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid IssueId { get; set; }
    public Guid AuthorId { get; set; }
    public Surface Via { get; set; }

    /// <summary>The description's version that was reviewed.</summary>
    public int Version { get; set; }

    /// <summary>What was checked, and what the reviewer makes of it. Markdown.</summary>
    [MaxLength(ReviewRules.MaxBody)]
    public required string Summary { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>As <see cref="Comment.SourceAuthor"/>.</summary>
    [MaxLength(200)]
    public string? SourceAuthor { get; set; }
}

internal sealed class ReviewConfiguration : IEntityTypeConfiguration<Review>
{
    public void Configure(EntityTypeBuilder<Review> builder)
    {
        builder.HasOne<Issue>().WithMany().HasWorkspaceForeignKey(r => r.IssueId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Member>().WithMany().HasWorkspaceForeignKey(r => r.AuthorId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(r => r.Via).HasConversion<string>().HasMaxLength(8);
        builder.HasIndex(r => new { r.WorkspaceId, r.IssueId, r.CreatedAt });
    }
}
