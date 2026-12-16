using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Users;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kupro.Api.Features.Voice.Reports;

/// <summary>Configuration section <c>VoiceReports</c> (task 059). Unset, as when self-hosted: nothing is offered or accepted.</summary>
public sealed class VoiceReportOptions
{
    public const string Section = "VoiceReports";

    /// <summary>
    /// On unless <c>false</c> (D11): the offer is always there, and nothing is sent without the person's yes to that
    /// recording. Nullable, because an unset deploy variable arrives as an empty string, which a bool can't be read from.
    /// </summary>
    public bool? Enabled { get; set; }

    /// <summary>Reports one person may send in 24 hours.</summary>
    public int PerPersonPerDay { get; set; } = 10;
}

/// <summary>Whether a workspace's members are offered to send Kupro a failed voice command. An Owner decides.</summary>
public enum VoiceReportSetting
{
    Allowed,
    Off,
}

/// <summary>What went wrong with the voice command.</summary>
public enum VoiceReportTrigger
{
    /// <summary>Kupro understood no change or place, or didn't find what was named.</summary>
    NotUnderstood,

    /// <summary>The recording came back without words.</summary>
    NothingHeard,

    /// <summary>The person said it isn't what they said.</summary>
    WrongReading,

    /// <summary>The change was applied, then undone.</summary>
    Undone,

    /// <summary>The answer was slow or never came.</summary>
    SlowOrFailed,
}

public enum VoiceReportStatus
{
    /// <summary>No operator has been through it.</summary>
    New,

    /// <summary>Reviewed; kept so the operator can listen again while working on it.</summary>
    Fixing,

    /// <summary>Done: the recording and the text are deleted.</summary>
    Closed,
}

public enum VoiceReportDeletion
{
    /// <summary>The person deleted it, which withdraws their consent.</summary>
    Person,

    /// <summary>An operator closed or deleted it.</summary>
    Operator,

    /// <summary>Its 30 days were up.</summary>
    Expired,
}

/// <summary>
/// One failed voice command a person chose to send to Kupro (task 059). Metadata only: what was said, understood and
/// noted lies beside the audio in object storage, because database backups outlive the 30 days (D10).
/// </summary>
public sealed class VoiceReport : ITenantOwned
{
    public Guid Id { get; set; }

    /// <summary>Where it was said. The report is the person's, not the workspace's: no Owner ever sees it.</summary>
    public Guid WorkspaceId { get; set; }

    public Guid UserId { get; set; }
    public VoiceReportTrigger Trigger { get; set; }
    public VoiceReportStatus Status { get; set; }

    /// <summary>Spoken language, <c>en</c> or <c>da</c>.</summary>
    public required string Language { get; set; }

    /// <summary>Length of the recording; null for a typed command.</summary>
    public double? AudioSeconds { get; set; }

    /// <summary>An operator rewrote it as a corpus case (task 048).</summary>
    public bool CorpusCase { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When Kupro's inbox was told that unreviewed reports are about to go.</summary>
    public DateTimeOffset? RemindedAt { get; set; }
}

/// <summary>
/// Proof of a person's yes and of the deletion that followed (GDPR Art. 7(1)). Outlives the report by
/// <see cref="VoiceReportService.ConsentRetentionMonths"/> months and holds nothing about what was said.
/// </summary>
public sealed class VoiceReportConsent
{
    /// <summary>The report's id.</summary>
    public Guid Id { get; set; }

    public Guid UserId { get; set; }
    public DateTimeOffset At { get; set; }
    public Surface Surface { get; set; }

    /// <summary>Which text the person said yes to: docs/voice-report-consent.md.</summary>
    public int TextVersion { get; set; }

    /// <summary>The language the text was shown in.</summary>
    public required string TextLanguage { get; set; }

    /// <summary>When the recording and the text were deleted; null while they exist.</summary>
    public DateTimeOffset? DeletedAt { get; set; }

    public VoiceReportDeletion? DeletedBy { get; set; }
}

internal sealed class VoiceReportConfiguration : IEntityTypeConfiguration<VoiceReport>
{
    public void Configure(EntityTypeBuilder<VoiceReport> builder)
    {
        builder.ToTable("voice_reports");
        builder.HasOne<Workspace>().WithMany().HasForeignKey(r => r.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(r => r.WorkspaceId);
        builder.HasIndex(r => new { r.UserId, r.CreatedAt });
        builder.HasIndex(r => r.CreatedAt);
        builder.Property(r => r.Trigger).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(8);
        builder.Property(r => r.Language).HasMaxLength(2);
    }
}

internal sealed class VoiceReportConsentConfiguration : IEntityTypeConfiguration<VoiceReportConsent>
{
    public void Configure(EntityTypeBuilder<VoiceReportConsent> builder)
    {
        builder.ToTable("voice_report_consents");
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(c => new { c.UserId, c.At });
        builder.HasIndex(c => c.DeletedAt);
        builder.Property(c => c.Surface).HasConversion<string>().HasMaxLength(16);
        builder.Property(c => c.TextLanguage).HasMaxLength(2);
        builder.Property(c => c.DeletedBy).HasConversion<string>().HasMaxLength(8);
    }
}
