using Kupro.Api.Auth;
using Kupro.Api.Features.Beta;
using Kupro.Api.Features.Users;
using Kupro.Api.Features.Workspaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kupro.Api.Features.Operators;

/// <summary>Guards <c>/api/v1/operator/*</c>: Kupro's own staff only, never an API token (<see cref="AuthExtensions.Policies.Operator"/>).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class OperatorAttribute : AuthorizeAttribute
{
    public OperatorAttribute() => Policy = AuthExtensions.Policies.Operator;
}

public enum OperatorActionKind
{
    /// <summary>Sent a beta invite.</summary>
    Invite,

    /// <summary>Re-sent an invite: a new link, the old one void.</summary>
    ResendInvite,

    /// <summary>Voided an unused invite.</summary>
    VoidInvite,

    /// <summary>Added AI hours to a workspace's month on its request (task 043).</summary>
    GrantHours,

    /// <summary>Declined a workspace's request for more AI hours, with a reply.</summary>
    DeclineHours,

    /// <summary>Retried a message the outbox gave up on (ADR-025). The note says its kind and how it went.</summary>
    RetryOutbox,

    /// <summary>Deleted a message the outbox gave up on, so it is never sent. The note says its kind.</summary>
    DeleteOutbox,

    /// <summary>Listed voice reports (task 059 D5): metadata only. The note is the filters and the page.</summary>
    ListVoiceReports,

    /// <summary>Opened a voice report: what a person said and what Kupro understood (task 059). The note is its id.</summary>
    OpenVoiceReport,

    /// <summary>Listened to a voice report's recording.</summary>
    ListenVoiceReport,

    /// <summary>Changed a voice report's status, corpus mark or note. Closing deletes its recording and text.</summary>
    UpdateVoiceReport,

    /// <summary>Deleted a voice report that couldn't be used.</summary>
    DeleteVoiceReport,
}

/// <summary>
/// Every operator write, and every look into a voice report, for the log (ADR-013 "Operator"). Points at the invite rather than copying its address, so
/// removing someone from the waitlist leaves no email behind here.
/// </summary>
public sealed class OperatorAction
{
    public Guid Id { get; set; }

    /// <summary>The operator's user.</summary>
    public Guid OperatorId { get; set; }

    public OperatorActionKind Kind { get; set; }

    /// <summary>The invite acted on; null once the person removed themselves.</summary>
    public Guid? InviteId { get; set; }

    /// <summary>The waitlist entry it was for, if any. No foreign key: entries are deleted, the log stays.</summary>
    public Guid? EntryId { get; set; }

    /// <summary>The workspace acted on, for actions on workspaces (task 041 adds them). Not a tenant key: the log is global.</summary>
    public Guid? TargetWorkspaceId { get; set; }

    public string? Note { get; set; }
    public DateTimeOffset At { get; set; }
}

internal sealed class OperatorActionConfiguration : IEntityTypeConfiguration<OperatorAction>
{
    public void Configure(EntityTypeBuilder<OperatorAction> builder)
    {
        builder.ToTable("operator_actions");
        builder.HasIndex(a => a.At);
        builder.HasIndex(a => a.InviteId);
        builder.HasIndex(a => a.TargetWorkspaceId);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.OperatorId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<BetaInvite>().WithMany().HasForeignKey(a => a.InviteId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Workspace>().WithMany().HasForeignKey(a => a.TargetWorkspaceId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(a => a.Kind).HasConversion<string>().HasMaxLength(24);
        builder.Property(a => a.Note).HasMaxLength(BetaConfiguration.NoteLength);
    }
}
