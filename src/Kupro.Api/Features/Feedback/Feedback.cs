using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kupro.Api.Features.Feedback;

/// <summary>Configuration section <c>Feedback</c> (task 047): the intake's rate limits and Kupro's own button.</summary>
public sealed class FeedbackOptions
{
    public const string Section = "Feedback";

    /// <summary>
    /// The feedback key Kupro's own button reports through (§5), from the operator's own workspace; its sites must
    /// include this server's <c>Api:PublicUrl</c>. Unset, as when self-hosted: Kupro shows no feedback button.
    /// </summary>
    public string? Key { get; set; }

    /// <summary>Reports one client address may send in an hour, over every key.</summary>
    public int ReportsPerAddressPerHour { get; set; } = 30;

    /// <summary>Reports one key may take in an hour, from every site it allows.</summary>
    public int ReportsPerKeyPerHour { get; set; } = 300;

    /// <summary>Reports one reporter (their ref, else their email) may send in an hour through one key.</summary>
    public int ReportsPerReporterPerHour { get; set; } = 10;
}

/// <summary>How the widget opens: its own floating button, or only from the host's button calling <c>open()</c>.</summary>
public enum FeedbackTrigger
{
    Floating,
    None,
}

/// <summary>Where the floating button sits.</summary>
public enum FeedbackPosition
{
    BottomRight,
    BottomLeft,
}

/// <summary>
/// A publishable intake key (task 047, ADR-005): it can only file feedback in one project, only from the sites it
/// allows. It is not a secret, since it sits in a web page's source, so it is stored as is. Revoked, never deleted.
/// </summary>
public sealed class FeedbackKey : ITenantOwned
{
    public const string Prefix = "kfb_pub_";

    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ProjectId { get; set; }

    /// <summary>The workspace's <c>feedback</c> agent member, which files the reports.</summary>
    public Guid AgentId { get; set; }

    public required string Name { get; set; }

    /// <summary><c>kfb_pub_</c> and 24 random letters and digits; unique across workspaces, as it alone finds the workspace.</summary>
    public required string Key { get; set; }

    /// <summary>Allowed origins, normalised: <c>https://host[:port]</c> (http for localhost only).</summary>
    public List<string> Origins { get; set; } = [];

    public FeedbackTrigger Trigger { get; set; }
    public FeedbackPosition Position { get; set; }
    public string? ButtonText { get; set; }

    /// <summary>The button's colour as <c>#rrggbb</c>; the widget's own accent when null.</summary>
    public string? Accent { get; set; }

    /// <summary>Email reporters when their issue moves (§3). Keys from before it was built have it off until an Owner turns it on.</summary>
    public bool StatusEmails { get; set; }

    /// <summary>How often the site's notification list hears about new reports (task 079).</summary>
    public FeedbackNotify Notify { get; set; }

    /// <summary>When <see cref="FeedbackNotify.Daily"/> sends, in UTC.</summary>
    public TimeOnly NotifyAtUtc { get; set; } = FeedbackNotifications.DefaultDailyAtUtc;

    /// <summary>The daily time the last daily email was for: a report filed late waits for the next one.</summary>
    public DateTimeOffset? NotifiedThrough { get; set; }

    public Guid CreatedById { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }

    /// <summary>When the widget last loaded its button on an allowed site, at most every 10 minutes: Settings shows it as live.</summary>
    public DateTimeOffset? LastSeenAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>
/// What came with a feedback issue that members don't see (task 047 D2): the reporter's own words before redaction,
/// the unmasked screenshot and who sent it. Owners read it on the web only.
/// </summary>
public sealed class FeedbackReport : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid IssueId { get; set; }

    /// <summary>The key it came through; null for a relayed report (a later part of task 047).</summary>
    public Guid? KeyId { get; set; }

    public string? ReporterRef { get; set; }
    public string? ReporterName { get; set; }

    /// <summary>Lower-cased. What the host claimed, unless <see cref="ReporterVerified"/>.</summary>
    public string? ReporterEmail { get; set; }

    /// <summary>The description as written, before redaction. Owners only.</summary>
    public required string RawDescription { get; set; }

    /// <summary>The unmasked screenshot, an <see cref="Attachments.Attachment.OwnerOnly"/> attachment.</summary>
    public Guid? RawScreenshotId { get; set; }

    /// <summary>The spot the reporter marked, as fractions 0–1 of the screenshot's width and height.</summary>
    public double? MarkX { get; set; }

    public double? MarkY { get; set; }

    /// <summary>The widget's id for this report: sent again after a lost answer, it gets the first one's reference.</summary>
    public Guid? SubmissionId { get; set; }

    /// <summary>The site it came from, as emails name it: <c>example.com</c>. Null on reports from before status emails.</summary>
    public string? Site { get; set; }

    /// <summary>The reporter is a signed-in person with a verified address, not a name a site claimed.</summary>
    public bool ReporterVerified { get; set; }

    /// <summary>The last status email; null before the first.</summary>
    public FeedbackStage? LastTold { get; set; }

    /// <summary>The issue that carries the rest of the work after a sprint close split the report's own.</summary>
    public Guid? FollowsIssueId { get; set; }

    /// <summary>Waits for the site's next summary or daily notification (task 079), rather than one of its own.</summary>
    public bool NotifyPending { get; set; }

    /// <summary>
    /// What that summary quotes: the masked first line as filed, since members may change the issue's title before it goes.
    /// </summary>
    public string? NotifyQuote { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class FeedbackKeyConfiguration : IEntityTypeConfiguration<FeedbackKey>
{
    public void Configure(EntityTypeBuilder<FeedbackKey> builder)
    {
        builder.HasOne<Workspace>().WithMany().HasForeignKey(k => k.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Project>().WithMany().HasWorkspaceForeignKey(k => k.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Member>().WithMany().HasWorkspaceForeignKey(k => k.AgentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Member>().WithMany().HasWorkspaceForeignKey(k => k.CreatedById).OnDelete(DeleteBehavior.Restrict);
        builder.Property(k => k.Name).HasMaxLength(100);
        builder.Property(k => k.Key).HasMaxLength(40);
        builder.Property(k => k.Trigger).HasConversion<string>().HasMaxLength(16);
        builder.Property(k => k.Position).HasConversion<string>().HasMaxLength(16);
        builder.Property(k => k.ButtonText).HasMaxLength(40);
        builder.Property(k => k.Accent).HasMaxLength(7);
        builder.Property(k => k.Notify).HasConversion<string>().HasMaxLength(8);
        builder.HasIndex(k => k.Key).IsUnique();
        builder.HasIndex(k => new { k.WorkspaceId, k.CreatedAt });
    }
}

internal sealed class FeedbackReportConfiguration : IEntityTypeConfiguration<FeedbackReport>
{
    public void Configure(EntityTypeBuilder<FeedbackReport> builder)
    {
        builder.HasOne<Workspace>().WithMany().HasForeignKey(r => r.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Issue>().WithMany().HasWorkspaceForeignKey(r => r.IssueId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FeedbackKey>().WithMany().HasWorkspaceForeignKey(r => r.KeyId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(r => r.ReporterRef).HasMaxLength(100);
        builder.Property(r => r.ReporterName).HasMaxLength(100);
        builder.Property(r => r.ReporterEmail).HasMaxLength(320);
        builder.Property(r => r.Site).HasMaxLength(260);
        builder.Property(r => r.LastTold).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<Issue>().WithMany().HasWorkspaceForeignKey(r => r.FollowsIssueId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(r => new { r.WorkspaceId, r.KeyId, r.SubmissionId }).IsUnique();
        builder.HasIndex(r => new { r.WorkspaceId, r.ReporterEmail, r.CreatedAt });
        builder.Property(r => r.RawDescription).HasMaxLength(FeedbackRequest.MaxDescription);
        builder.HasIndex(r => new { r.WorkspaceId, r.IssueId }).IsUnique();

        // The per-key and per-reporter rate limits count the last hour's reports.
        builder.HasIndex(r => new { r.WorkspaceId, r.KeyId, r.CreatedAt });

        builder.Property(r => r.NotifyQuote).HasMaxLength(200);

        // The notification job finds the reports waiting for a summary, over every workspace.
        builder.HasIndex(r => r.KeyId).HasFilter("notify_pending").HasDatabaseName("ix_feedback_reports_notify_pending");
    }
}
