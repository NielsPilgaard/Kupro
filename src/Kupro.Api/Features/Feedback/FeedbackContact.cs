using System.Text.Json.Serialization;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kupro.Api.Features.Feedback;

/// <summary>What a reporter was last told about their report (task 047 §3).</summary>
public enum FeedbackStage
{
    Received,
    InProgress,
    Fixed,
    Closed,
}

/// <summary>
/// An address that reports named as theirs, in one workspace (task 047 §3): whether its owner confirmed it, and whether
/// they said stop. Anyone can name any address, so nothing but the confirmation goes to an unconfirmed one. The row stays
/// after a stop: without it the next report would start the emails again.
/// </summary>
public sealed class FeedbackContact : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }

    /// <summary>Lower-cased. Null once the address's last report was deleted; <see cref="EmailHash"/> is left (task 060).</summary>
    public string? Email { get; set; }

    /// <summary>
    /// Only when <see cref="Email"/> is gone: enough to know the address again if it reports again, so a stop and a
    /// confirmation still hold and the limit on confirmations still counts. Still personal data: whoever has the database
    /// can check a guessed address against it. Never exported.
    /// </summary>
    [JsonIgnore]
    public byte[]? EmailHash { get; set; }

    /// <summary><c>en</c> or <c>da</c>, from the page they last reported on.</summary>
    public required string Language { get; set; }

    /// <summary>SHA-256 of the newest confirmation link's token; null before the first, and after a stop. Never exported.</summary>
    [JsonIgnore]
    public byte[]? ConfirmTokenHash { get; set; }

    public DateTimeOffset? ConfirmSentAt { get; set; }

    /// <summary>Confirmations sent so far: capped, as anyone can make Kupro send one.</summary>
    public int ConfirmsSent { get; set; }

    public DateTimeOffset? ConfirmedAt { get; set; }
    public DateTimeOffset? StoppedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class FeedbackContactConfiguration : IEntityTypeConfiguration<FeedbackContact>
{
    public void Configure(EntityTypeBuilder<FeedbackContact> builder)
    {
        builder.HasOne<Workspace>().WithMany().HasForeignKey(c => c.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(c => c.Email).HasMaxLength(320);
        builder.Property(c => c.Language).HasMaxLength(2);
        builder.HasIndex(c => new { c.WorkspaceId, c.Email }).IsUnique();
        builder.HasIndex(c => c.ConfirmTokenHash).IsUnique();
        builder.HasIndex(c => new { c.WorkspaceId, c.EmailHash });
    }
}
