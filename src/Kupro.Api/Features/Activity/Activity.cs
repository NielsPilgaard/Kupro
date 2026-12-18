using System.Text.Json;
using System.Text.Json.Serialization;
using Kupro.Api.Data;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kupro.Api.Features.Activity;

/// <summary>Where an action came from; shown as "via MCP" in the UI (design guide, toasts).</summary>
public enum Surface
{
    Api,
    Web,
    Cli,
    Mcp,

    /// <summary>The meeting agent applying a proposal (task 015).</summary>
    Meeting,

    /// <summary>An import from another tracker (ADR-019): "via Jira import".</summary>
    Import,

    /// <summary>A person applying what they said to voice control (task 036): the web sends it with the change.</summary>
    Voice,

    /// <summary>A report from the feedback widget, filed by the workspace's <c>feedback</c> agent (task 047).</summary>
    Feedback,
}

/// <summary>
/// Append-only activity log (ADR-008). The actor is a member: for agent tokens the agent member, whose owner is the
/// user it acts for (ADR-001 attribution).
/// </summary>
public sealed class ActivityEntry : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid IssueId { get; set; }
    public Guid ActorId { get; set; }
    public Surface Via { get; set; }

    /// <summary><c>created</c>, <c>updated</c>, <c>relation_added</c>, <c>relation_removed</c>, <c>commented</c>...</summary>
    public required string Kind { get; set; }

    /// <summary>JSON: for <c>updated</c>, <c>{ "field": { "from": ..., "to": ... } }</c>.</summary>
    public string? Data { get; set; }

    /// <summary>Meeting proposal this change applied or undid (task 015); links the entry to its transcript snippet.</summary>
    public Guid? ProposalId { get; set; }

    /// <summary>What the person said to voice control to make this change (task 036); null otherwise.</summary>
    public string? Said { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class ActivityEntryConfiguration : IEntityTypeConfiguration<ActivityEntry>
{
    public void Configure(EntityTypeBuilder<ActivityEntry> builder)
    {
        builder.ToTable("activity");
        builder.HasOne<Issue>().WithMany().HasWorkspaceForeignKey(a => a.IssueId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Member>().WithMany().HasWorkspaceForeignKey(a => a.ActorId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(a => a.Via).HasConversion<string>().HasMaxLength(8);
        builder.Property(a => a.Kind).HasMaxLength(32);
        builder.Property(a => a.Data).HasColumnType("jsonb");
        builder.Property(a => a.Said).HasMaxLength(WorkspaceAccessFilter.SaidMaxLength);
        builder.HasOne<MeetingProposal>().WithMany().HasWorkspaceForeignKey(a => a.ProposalId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(a => new { a.WorkspaceId, a.IssueId, a.CreatedAt });

        // A person's latest changes: voice's "den også" reads the last few minutes on every command (task 048).
        builder.HasIndex(a => new { a.WorkspaceId, a.ActorId, a.CreatedAt });
    }
}

/// <summary>One field change in an <c>updated</c> entry.</summary>
public sealed record FieldChange(object? From, object? To);

/// <summary>
/// Adds activity entries to the caller's DbContext so they commit in the same SaveChanges as the change itself.
/// Only feature services that own the changed entity call this.
/// </summary>
public sealed class ActivityLog(WorkspaceContext workspace, TimeProvider clock)
{
    // Enums as names (camelCase, like the API), so the feed reads "inProgress" rather than an ordinal.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public void Record(KuproDbContext db, Guid issueId, string kind, object? data = null) =>
        db.Activity.Add(new ActivityEntry
        {
            Id = Guid.CreateVersion7(),
            WorkspaceId = workspace.RequireWorkspaceId(),
            IssueId = issueId,
            ActorId = workspace.MemberId,
            Via = workspace.Surface,
            Kind = kind,
            Data = data is null ? null : JsonSerializer.Serialize(data, Json),
            ProposalId = workspace.ProposalId,
            Said = workspace.Surface == Surface.Voice ? workspace.Said : null,
            CreatedAt = clock.GetUtcNow(),
        });

    /// <summary>An entry from an import, with the source's actor and time rather than the running job's (ADR-019 IMP-002).</summary>
    public void RecordImported(KuproDbContext db, Guid issueId, string kind, Guid actorId, DateTimeOffset at, object? data = null) =>
        db.Activity.Add(new ActivityEntry
        {
            Id = Guid.CreateVersion7(),
            WorkspaceId = workspace.RequireWorkspaceId(),
            IssueId = issueId,
            ActorId = actorId,
            Via = Surface.Import,
            Kind = kind,
            Data = data is null ? null : JsonSerializer.Serialize(data, Json),
            CreatedAt = at,
        });
}
