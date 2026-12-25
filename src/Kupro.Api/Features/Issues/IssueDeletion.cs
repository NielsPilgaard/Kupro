using System.Globalization;
using Kupro.Api.Data;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Npgsql;

namespace Kupro.Api.Features.Issues;

/// <summary>
/// What is left of a deleted issue (task 060 D6): its key, who deleted it, when and from where. Never its title or
/// text, which may be the reason it was deleted.
/// </summary>
public sealed class IssueDeletion : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public required string Key { get; set; }
    public Guid DeletedById { get; set; }
    public Surface Via { get; set; }
    public DateTimeOffset DeletedAt { get; set; }
}

internal sealed class IssueDeletionConfiguration : IEntityTypeConfiguration<IssueDeletion>
{
    public void Configure(EntityTypeBuilder<IssueDeletion> builder)
    {
        builder.HasOne<Workspace>().WithMany().HasForeignKey(d => d.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Member>().WithMany().HasWorkspaceForeignKey(d => d.DeletedById).OnDelete(DeleteBehavior.Restrict);
        builder.Property(d => d.Key).HasMaxLength(24);
        builder.Property(d => d.Via).HasConversion<string>().HasMaxLength(8);
        builder.HasIndex(d => new { d.WorkspaceId, d.Key });
    }
}

public enum DeletionBlockerKind
{
    /// <summary>Time is or was logged on it (ADR-021).</summary>
    Time,

    /// <summary>It is in a closed sprint, or in one's report (ADR-020).</summary>
    ClosedSprint,

    /// <summary>Someone else created it, and the caller isn't an Owner.</summary>
    NotCreator,
}

/// <param name="Kind">Why the issue can't be deleted.</param>
/// <param name="IssueKey">The issue itself, or one of its sub-issues.</param>
public sealed record DeletionBlocker(DeletionBlockerKind Kind, string IssueKey);

/// <summary>What deleting an issue takes with it, and what stops it.</summary>
/// <param name="Key">The issue's key.</param>
/// <param name="SubIssues">Issues under it, at any depth. They are deleted too.</param>
/// <param name="Comments">Comments on it and its sub-issues.</param>
/// <param name="Files">Files on it and its sub-issues.</param>
/// <param name="BlockerCount">All blockers; the list stops at 50.</param>
/// <param name="Blockers">Empty when the caller can delete it.</param>
public sealed record IssueDeletionCheck(
    string Key, int SubIssues, int Comments, int Files, int BlockerCount, IReadOnlyList<DeletionBlocker> Blockers);

/// <summary>Who deleted an issue, sent as <c>deletion</c> with <c>issue_not_found</c>.</summary>
public sealed record IssueDeletionTrace(string Key, MemberRef By, Surface Via, DateTimeOffset At);

/// <summary>Who wants to delete.</summary>
/// <param name="IsAgent">An agent deletes only what it created itself, whoever it acts for.</param>
public readonly record struct Deleter(Guid MemberId, Guid UserId, WorkspaceRole Role, bool IsAgent);

/// <summary>Who made an issue.</summary>
/// <param name="AgentOwnerId">The user the creator acts for, when it is an agent.</param>
/// <param name="FromMeeting">The meeting agent made it.</param>
/// <param name="ApprovedById">The member who approved the meeting proposal it came from, if that is known.</param>
public readonly record struct IssueOrigin(Guid CreatedById, Guid? AgentOwnerId, bool FromMeeting, Guid? ApprovedById);

public static class IssueDeletionRules
{
    /// <summary>
    /// Members delete what they created, Owners anything (task 060 D5). Created counts what an agent made for them. The
    /// meeting agent acts for the whole meeting, so there it is whoever approved the proposal, and never the agent's owner.
    /// </summary>
    public static bool MayDelete(Deleter who, IssueOrigin origin) =>
        origin.CreatedById == who.MemberId
        || (!who.IsAgent
            && (who.Role == WorkspaceRole.Owner
                || (origin.FromMeeting ? origin.ApprovedById == who.MemberId : origin.AgentOwnerId == who.UserId)));
}

internal static class IssueDeletions
{
    /// <summary>The numbers deleted issues had under a project key. They are never handed out again.</summary>
    public static async Task<List<int>> DeletedNumbersAsync(KuproDbContext db, string projectKey, CancellationToken ct)
    {
        var prefix = projectKey + "-";
        var keys = await db.IssueDeletions.Where(d => d.Key.StartsWith(prefix)).Select(d => d.Key).ToListAsync(ct);
        return keys.ConvertAll(k => int.Parse(k.AsSpan(prefix.Length), CultureInfo.InvariantCulture));
    }

    /// <summary>A write that lost the race with a delete: the issue it points at is gone.</summary>
    public static bool IssueIsGone(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation, ConstraintName: { } name }
        && (name.Contains("_issues_workspace_id_issue_id", StringComparison.Ordinal) || name.Contains("_parent_id", StringComparison.Ordinal));
}
