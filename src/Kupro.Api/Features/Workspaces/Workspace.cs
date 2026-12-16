using Kupro.Api.Features.Users;
using Kupro.Api.Features.Voice.Reports;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kupro.Api.Features.Workspaces;

/// <summary>The tenant and billing unit (ADR-009, ADR-013).</summary>
public sealed class Workspace
{
    public Guid Id { get; set; }
    public required string Slug { get; set; }
    public required string Name { get; set; }

    /// <summary>Capacity per person per week for the delivery plan (ADR-008). Default 37, Danish full time.</summary>
    public decimal HoursPerWeek { get; set; }

    /// <summary>Time registration (ADR-021): off by default, an Owner turns it on. Off keeps existing entries readable.</summary>
    public bool TimeRegistration { get; set; }

    /// <summary>Whether members are offered to send Kupro a failed voice command (task 059). An Owner can turn it off.</summary>
    public VoiceReportSetting VoiceReports { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public enum MemberKind
{
    Human,
    Agent,
}

/// <summary>Ordered by power, so <c>role &gt;= Member</c> reads naturally.</summary>
public enum WorkspaceRole
{
    Guest,
    Member,
    Owner,
}

public enum MemberStatus
{
    Invited,
    Active,
    Deactivated,

    /// <summary>A person from an imported tracker: no login, no seat, outside the guest cap (ADR-013, ADR-019).</summary>
    Placeholder,
}

/// <summary>
/// A human or agent in a workspace. Never deleted: deactivation keeps history and attribution (ADR-013). The one
/// exception is a placeholder merged into a member, once every reference has moved to that member.
/// Agents act on behalf of <see cref="UserId"/>, their owner.
/// </summary>
public sealed class Member : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public MemberKind Kind { get; set; }

    /// <summary>Human: the user. Agent: the owning user. Null for a pending invite and a placeholder.</summary>
    public Guid? UserId { get; set; }

    public string? AgentName { get; set; }

    /// <summary>Lower-cased email the invite was sent to.</summary>
    public string? InviteEmail { get; set; }

    /// <summary>A placeholder's name from the source, kept while it is invited; the user's own name takes over on joining.</summary>
    public string? DisplayName { get; set; }

    /// <summary>Lower-cased email from the source, when it had one. The default address for inviting the placeholder.</summary>
    public string? PlaceholderEmail { get; set; }

    public WorkspaceRole Role { get; set; }

    /// <summary>Billing access on top of the role (ADR-013). Humans only; Owners have it regardless.</summary>
    public bool CanManageBilling { get; set; }

    public MemberStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? JoinedAt { get; set; }
    public DateTimeOffset? DeactivatedAt { get; set; }
}

internal sealed class WorkspaceConfiguration : IEntityTypeConfiguration<Workspace>
{
    public void Configure(EntityTypeBuilder<Workspace> builder)
    {
        builder.HasIndex(w => w.Slug).IsUnique();
        builder.Property(w => w.Slug).HasMaxLength(40);
        builder.Property(w => w.Name).HasMaxLength(100);
        builder.Property(w => w.HoursPerWeek).HasPrecision(5, 2);
        builder.Property(w => w.VoiceReports).HasConversion<string>().HasMaxLength(8).HasDefaultValue(VoiceReportSetting.Allowed);
    }
}

internal sealed class MemberConfiguration : IEntityTypeConfiguration<Member>
{
    public void Configure(EntityTypeBuilder<Member> builder)
    {
        builder.HasOne<Workspace>().WithMany().HasForeignKey(m => m.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(m => m.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(m => m.Role).HasConversion<string>().HasMaxLength(16);
        builder.Property(m => m.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(m => m.AgentName).HasMaxLength(64);
        builder.Property(m => m.InviteEmail).HasMaxLength(320);
        builder.Property(m => m.DisplayName).HasMaxLength(200);
        builder.Property(m => m.PlaceholderEmail).HasMaxLength(320);

        // Seat count (ADR-013 IMP-003); workspace_id first, as in every tenant index (ADR-009).
        builder.HasIndex(m => new { m.WorkspaceId, m.Kind, m.Status });
        builder.HasIndex(m => new { m.WorkspaceId, m.UserId }).IsUnique().HasFilter("kind = 'Human' AND user_id IS NOT NULL");
        builder.HasIndex(m => new { m.WorkspaceId, m.AgentName }).IsUnique().HasFilter("kind = 'Agent'");
        builder.HasIndex(m => new { m.WorkspaceId, m.InviteEmail }).IsUnique().HasFilter("status = 'Invited'");
        builder.HasIndex(m => m.UserId);
        builder.HasIndex(m => m.InviteEmail).HasFilter("status = 'Invited'");
    }
}
