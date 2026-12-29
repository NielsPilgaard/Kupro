using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Issues;
using Kupro.Api.Tenancy;
using Microsoft.AspNetCore.SignalR;

namespace Kupro.Api.Features.Realtime;

/// <summary>
/// Pushes changes to the current workspace's group. Feature services call it after SaveChanges succeeds. Best effort:
/// the change is already committed, so a failed push is logged, never thrown; clients refetch on reconnect. Also where
/// cached plans are invalidated, before the push so a failed push can't skip it and a client told to refetch reads fresh.
/// </summary>
public sealed partial class RealtimeEvents(
    IHubContext<WorkspaceHub, IWorkspaceClient> hub, WorkspaceContext workspace, WorkspaceCache cache, ILogger<RealtimeEvents> logger)
{
    public Task IssuesAsync(IReadOnlyList<IssueSummary> items, bool created = false)
    {
        if (items.Count == 0)
        {
            return Task.CompletedTask;
        }

        cache.Invalidate();
        return SendAsync(client => client.Issues(new IssuesEvent(items, created, workspace.MemberId, workspace.Surface)));
    }

    public Task IssuesDeletedAsync(IReadOnlyList<string> keys)
    {
        cache.Invalidate();
        return SendAsync(client => client.IssuesDeleted(new IssuesDeletedEvent(keys, workspace.MemberId, workspace.Surface)));
    }

    public Task ChangedAsync(ChangeTopic topic, string? issueKey = null)
    {
        // Issue is here because relations feed the plan's dependencies. Meetings change issues through IssueService.
        if (topic is ChangeTopic.Issue or ChangeTopic.Sprints or ChangeTopic.Plan)
        {
            cache.Invalidate();
        }

        return SendAsync(client => client.Changed(new ChangedEvent(topic, issueKey, workspace.MemberId, workspace.Surface)));
    }

    /// <summary>
    /// A change to <paramref name="workspaceId"/>'s meeting usage: extra hours granted, automatically or by
    /// the operator, or declined (task 043). Open meeting panels and AI pages refetch it, so the microphone comes back at once.
    /// The decision is Kupro's, not a member's, so the actor is empty.
    /// </summary>
    public Task MeetingUsageChangedAsync(Guid workspaceId) =>
        SendAsync(workspaceId, client => client.Changed(new ChangedEvent(ChangeTopic.Meetings, null, Guid.Empty, Surface.Api)));

    private Task SendAsync(Func<IWorkspaceClient, Task> send) =>
        workspace.WorkspaceId is { } id ? SendAsync(id, send) : Task.CompletedTask;

    private async Task SendAsync(Guid id, Func<IWorkspaceClient, Task> send)
    {
        try
        {
            await send(hub.Clients.Group(WorkspaceHub.Group(id)));
        }
#pragma warning disable CA1031 // A push failure must not fail a write that has already committed.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogPushFailed(logger, ex, id);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Realtime push to workspace {WorkspaceId} failed")]
    private static partial void LogPushFailed(ILogger logger, Exception exception, Guid workspaceId);
}
