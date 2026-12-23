using System.Text.Json.Serialization;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kupro.Api.Features.Feedback;

/// <summary>How often a site's notification list hears about new reports (task 079).</summary>
public enum FeedbackNotify
{
    /// <summary>One message a report; past <see cref="FeedbackNotifications.EachPerHour"/> in an hour, one summary for the rest.</summary>
    Each,

    /// <summary>One message a day, at <see cref="FeedbackKey.NotifyAtUtc"/>, with the reports since the last one; nothing on a quiet day.</summary>
    Daily,

    Off,
}

/// <summary>Where a notification goes. Email only for now; SMS or Matrix would each be a new channel and sender.</summary>
public enum FeedbackNotifyChannel
{
    Email,
}

/// <summary>
/// An address a site's new reports are sent to (task 079), added by an Owner. Anyone can be typed in, so nothing but the
/// confirmation goes to it until someone there confirms. A stop is for good, unless an Owner asks again and they confirm.
/// Removing keeps the row (<see cref="RemovedAt"/>), so adding the address again can't reset its stop or its confirmations.
/// </summary>
public sealed class FeedbackNotifyTarget : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid KeyId { get; set; }
    public FeedbackNotifyChannel Channel { get; set; }

    /// <summary>Lower-cased for email.</summary>
    public required string Address { get; set; }

    /// <summary><c>en</c> or <c>da</c>: the adding Owner's language.</summary>
    public required string Language { get; set; }

    /// <summary>SHA-256 of the newest confirmation link's token; null when none is open. Never exported.</summary>
    [JsonIgnore]
    public byte[]? ConfirmTokenHash { get; set; }

    public DateTimeOffset? ConfirmSentAt { get; set; }

    /// <summary>Confirmations sent so far: capped, as an Owner can type any address.</summary>
    public int ConfirmsSent { get; set; }

    public DateTimeOffset? ConfirmedAt { get; set; }
    public DateTimeOffset? StoppedAt { get; set; }

    /// <summary>Taken off the list by an Owner; added again, the row comes back as it was.</summary>
    public DateTimeOffset? RemovedAt { get; set; }

    public Guid AddedById { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class FeedbackNotifyTargetConfiguration : IEntityTypeConfiguration<FeedbackNotifyTarget>
{
    public void Configure(EntityTypeBuilder<FeedbackNotifyTarget> builder)
    {
        builder.HasOne<Workspace>().WithMany().HasForeignKey(t => t.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FeedbackKey>().WithMany().HasWorkspaceForeignKey(t => t.KeyId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Member>().WithMany().HasWorkspaceForeignKey(t => t.AddedById).OnDelete(DeleteBehavior.Restrict);
        builder.Property(t => t.Channel).HasConversion<string>().HasMaxLength(16);
        builder.Property(t => t.Address).HasMaxLength(320);
        builder.Property(t => t.Language).HasMaxLength(2);
        builder.HasIndex(t => new { t.WorkspaceId, t.KeyId, t.Channel, t.Address }).IsUnique();
        builder.HasIndex(t => t.ConfirmTokenHash).IsUnique();
    }
}
