using Kupro.Api.Features.Users;
using Kupro.Api.Features.Workspaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kupro.Api.Features.Beta;

/// <summary>How many people would use Kupro, as asked on the beta page.</summary>
public enum TeamSize
{
    /// <summary>Just me.</summary>
    One,

    /// <summary>2–5 people.</summary>
    TwoToFive,

    /// <summary>6–20 people.</summary>
    SixToTwenty,

    /// <summary>21 or more.</summary>
    TwentyOnePlus,
}

/// <summary>The tracker a team uses today.</summary>
public enum CurrentTool
{
    Jira,
    AzureDevOps,
    Linear,
    GitHubIssues,
    Trello,
    Other,
    None,
}

/// <summary>Whether the team uses AI coding agents.</summary>
public enum AiAgentUse
{
    Yes,
    Sometimes,
    No,
}

/// <summary>
/// Someone who asked for a place in the private beta (task 040, ADR-013 "Private beta"). Not tenant-owned: it exists
/// before any workspace. Counts only once confirmed; unconfirmed entries go after 7 days, uninvited ones 12 months after
/// confirming, and the entry is removed once its invite is accepted (the answers move to the invite).
/// </summary>
public sealed class WaitlistEntry
{
    public Guid Id { get; set; }

    /// <summary>Lower-cased.</summary>
    public required string Email { get; set; }

    /// <summary><c>en</c> or <c>da</c>: the language of the page they signed up on, and of every email to them.</summary>
    public required string Language { get; set; }

    public TeamSize? TeamSize { get; set; }
    public CurrentTool? CurrentTool { get; set; }
    public AiAgentUse? AiAgents { get; set; }

    /// <summary>"What would make you switch", at most 500 characters.</summary>
    public string? SwitchReason { get; set; }

    /// <summary>The consent text the person ticked, as shown to them.</summary>
    public required string ConsentText { get; set; }

    public DateTimeOffset ConsentAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }

    /// <summary>SHA-256 of the confirmation link's token; null once confirmed.</summary>
    public byte[]? ConfirmTokenHash { get; set; }

    public DateTimeOffset? ConfirmSentAt { get; set; }
}

/// <summary>
/// A place in the beta: lets its holder create one workspace (task 040). Sent to a waitlist entry or to any email the
/// operator names. Opening the link signed in binds it to that user, whatever email they signed up with; creating a
/// workspace uses it. Task 041 turns a used invite into the workspace's free-access record.
/// </summary>
public sealed class BetaInvite
{
    public Guid Id { get; set; }

    /// <summary>Where the invite was sent, lower-cased.</summary>
    public required string Email { get; set; }

    public required string Language { get; set; }

    /// <summary>The waitlist entry it was sent to; null for a direct invite, and once the entry is removed.</summary>
    public Guid? EntryId { get; set; }

    /// <summary>The operator's note, e.g. "Batch 4: Jira teams" or "Met at Driving IT".</summary>
    public string? Note { get; set; }

    /// <summary>SHA-256 of the link's token. A re-send replaces it, which voids the old link.</summary>
    public required byte[] TokenHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset SentAt { get; set; }

    /// <summary>The link works until then (30 days from the last send) for binding; a bound invite doesn't expire.</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>The operator who sent it.</summary>
    public Guid InvitedById { get; set; }

    public DateTimeOffset? VoidedAt { get; set; }

    /// <summary>The user who opened the link signed in: the invite is theirs from then on.</summary>
    public Guid? BoundUserId { get; set; }

    public DateTimeOffset? BoundAt { get; set; }

    /// <summary>When the holder created a workspace with it: one invite, one workspace.</summary>
    public DateTimeOffset? UsedAt { get; set; }

    /// <summary>The workspace created with it, free while the beta runs (ADR-013). Not a tenant key: invites are global.</summary>
    public Guid? CreatedWorkspaceId { get; set; }

    // The waitlist answers, kept with the account's invite record once the invite is accepted and the entry removed.
    public DateTimeOffset? JoinedWaitlistAt { get; set; }
    public TeamSize? TeamSize { get; set; }
    public CurrentTool? CurrentTool { get; set; }
    public AiAgentUse? AiAgents { get; set; }
    public string? SwitchReason { get; set; }
}

internal sealed class BetaConfiguration : IEntityTypeConfiguration<WaitlistEntry>, IEntityTypeConfiguration<BetaInvite>
{
    public const int EmailLength = 320;
    public const int SwitchReasonLength = 500;
    public const int ConsentLength = 1000;
    public const int NoteLength = 500;

    public void Configure(EntityTypeBuilder<WaitlistEntry> builder)
    {
        builder.ToTable("waitlist_entries");
        builder.HasIndex(e => e.Email).IsUnique();
        builder.HasIndex(e => e.ConfirmTokenHash).IsUnique();
        builder.HasIndex(e => e.CreatedAt);
        builder.Property(e => e.Email).HasMaxLength(EmailLength);
        builder.Property(e => e.Language).HasMaxLength(8);
        builder.Property(e => e.TeamSize).HasConversion<string>().HasMaxLength(16);
        builder.Property(e => e.CurrentTool).HasConversion<string>().HasMaxLength(16);
        builder.Property(e => e.AiAgents).HasConversion<string>().HasMaxLength(16);
        builder.Property(e => e.SwitchReason).HasMaxLength(SwitchReasonLength);
        builder.Property(e => e.ConsentText).HasMaxLength(ConsentLength);
    }

    public void Configure(EntityTypeBuilder<BetaInvite> builder)
    {
        builder.ToTable("beta_invites");
        builder.HasIndex(i => i.TokenHash).IsUnique();
        builder.HasIndex(i => i.Email);
        builder.HasIndex(i => i.EntryId);
        builder.HasIndex(i => i.BoundUserId);
        builder.HasIndex(i => i.CreatedWorkspaceId);
        builder.HasOne<WaitlistEntry>().WithMany().HasForeignKey(i => i.EntryId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<User>().WithMany().HasForeignKey(i => i.BoundUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(i => i.InvitedById).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Workspace>().WithMany().HasForeignKey(i => i.CreatedWorkspaceId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(i => i.Email).HasMaxLength(EmailLength);
        builder.Property(i => i.Language).HasMaxLength(8);
        builder.Property(i => i.Note).HasMaxLength(NoteLength);
        builder.Property(i => i.TeamSize).HasConversion<string>().HasMaxLength(16);
        builder.Property(i => i.CurrentTool).HasConversion<string>().HasMaxLength(16);
        builder.Property(i => i.AiAgents).HasConversion<string>().HasMaxLength(16);
        builder.Property(i => i.SwitchReason).HasMaxLength(SwitchReasonLength);
    }
}
