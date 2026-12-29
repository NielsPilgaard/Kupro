using System.Text.Json;
using Kupro.Api.Features.Issues;
using Kupro.Import.Snapshot;

namespace Kupro.Api.Features.Imports;

/// <summary>
/// One item through the mapping: the plan and the commit both ask here, so a plan can't promise what a commit doesn't
/// write. Anything the saved mapping doesn't name (it appeared after the mapping was saved) gets the proposed default.
/// </summary>
public sealed class MappedSource
{
    private readonly ImportMapping _mapping;
    private readonly DateTimeOffset? _cutoff;
    private readonly Dictionary<string, SourceItemType> _types;
    private readonly Dictionary<string, string> _statuses;
    private readonly Dictionary<string, SourceProject> _projects;

    public MappedSource(SnapshotHeader header, ImportMapping mapping, DateTimeOffset now)
    {
        _mapping = mapping;
        SkipEpics = mapping.Scope.SkipEpics.ToHashSet(StringComparer.Ordinal);
        _cutoff = mapping.Scope.ClosedOlderThanMonths is { } months ? now.AddMonths(-months) : null;
        _types = header.ItemTypes.DistinctBy(t => t.Id).ToDictionary(t => t.Id, StringComparer.Ordinal);
        _statuses = header.Statuses.DistinctBy(s => s.Id).ToDictionary(s => s.Id, s => s.Name, StringComparer.Ordinal);
        _projects = header.Projects.DistinctBy(p => p.Id).ToDictionary(p => p.Id, StringComparer.Ordinal);
    }

    public FoldEnd Fold => _mapping.Fold;

    /// <summary>A status that appeared after the mapping was saved has no state yet: Todo, and worth a look.</summary>
    public bool NeedsReview(string status) => !_mapping.States.ContainsKey(status) || _mapping.StatusesToReview.Contains(status);

    /// <summary>In a project and of a type the import reads. Whether it is left out with its Epic takes the whole tree (<see cref="EpicTree"/>).</summary>
    public bool Reads(SourceItem item) => ReadsProject(item.Project) && !_mapping.Scope.SkipTypes.Contains(item.Type);

    public bool ReadsProject(string sourceProject) => _mapping.Scope.Projects.Count == 0 || _mapping.Scope.Projects.Contains(sourceProject);

    /// <summary>The mapping's versions or, when it leaves them out, every one with a date in a project the import reads (task 084).</summary>
    public bool IsMilestone(SourceVersion version) =>
        version.Date is not null && (_mapping.MilestoneVersions?.Contains(version.Id) ?? ReadsProject(version.Project));

    public bool InScope(SourceItem item) => Reads(item) && !(item.Resolved < _cutoff);

    /// <summary>The owner decided on at least one Epic: the import follows the source's tree to find an item's project.</summary>
    public bool ByEpic => _mapping.EpicProjects.Count > 0 || _mapping.Scope.SkipEpics.Count > 0;

    /// <summary>Epics the owner made projects, with the project each becomes.</summary>
    public IReadOnlyDictionary<string, ProjectTarget> EpicProjects => _mapping.EpicProjects;

    /// <summary>Epics left out with everything under them.</summary>
    public IReadOnlySet<string> SkipEpics { get; }

    public string StatusName(string status) => _statuses.GetValueOrDefault(status) ?? status;

    public FitInput Input(SourceItem item)
    {
        var target = Type(item);
        return new FitInput(item.Id, target.Type, item.Parent, _types.GetValueOrDefault(item.Type)?.Level, target.Checklist);
    }

    public TypeTarget Type(SourceItem item) =>
        _mapping.Types.GetValueOrDefault(item.Type) ?? ImportMappingDefaults.ProposeType(_types.GetValueOrDefault(item.Type)?.Name ?? item.Type);

    public ProjectTarget Project(string sourceProject) =>
        _mapping.Projects.GetValueOrDefault(sourceProject)
        ?? ImportMappingDefaults.ProposeProject(_projects.GetValueOrDefault(sourceProject) ?? new SourceProject { Id = sourceProject, Name = sourceProject });

    /// <summary>Headcount steps for a project the import creates: the first source project mapped to it that has any.</summary>
    public IReadOnlyList<SourceCapacity> Capacity(string projectKey) =>
        _projects.Values.Where(p => Project(p.Id).Key == projectKey).Select(p => p.Capacity).FirstOrDefault(c => c is { Count: > 0 }) ?? [];

    /// <summary>Hour budget for a project the import creates: the first source project mapped to it that has one.</summary>
    public SourceBudget? Budget(string projectKey) =>
        _projects.Values.Where(p => Project(p.Id).Key == projectKey).Select(p => p.Budget).FirstOrDefault(b => b is not null);

    /// <summary>The Kupro type a source type ID maps to, for a change in the history.</summary>
    public IssueType TypeOf(string sourceType) =>
        (_mapping.Types.GetValueOrDefault(sourceType) ?? ImportMappingDefaults.ProposeType(_types.GetValueOrDefault(sourceType)?.Name ?? sourceType)).Type;

    /// <summary>
    /// A status with no state yet is Todo: no item is skipped for its status (ADR-019 States). A Done item with a
    /// canceling field value (a Jira resolution) is Canceled.
    /// </summary>
    public IssueState State(SourceItem item)
    {
        var state = State(item.Status);
        if (state is IssueState.Done && _mapping.CanceledValues.Any(c => Has(item, c.Key, c.Value)))
        {
            return IssueState.Canceled;
        }

        return item.Sprint is null && _mapping.BacklogWithoutSprint.Contains(item.Status, StringComparer.Ordinal) ? IssueState.Backlog : state;
    }

    private static bool Has(SourceItem item, string field, IReadOnlyList<string> values) =>
        item.Fields.TryGetValue(field, out var value) && value.ValueKind switch
        {
            JsonValueKind.String => values.Contains(value.GetString()!, StringComparer.OrdinalIgnoreCase),
            JsonValueKind.Array => value.EnumerateArray().Any(v => v.ValueKind == JsonValueKind.String && values.Contains(v.GetString()!, StringComparer.OrdinalIgnoreCase)),
            _ => false,
        };

    public IssueState State(string status) => _mapping.States.TryGetValue(status, out var state) ? state : IssueState.Todo;

    public IssuePriority Priority(SourceItem item) =>
        _mapping.UrgentValues.Any(u => Has(item, u.Key, u.Value)) ? IssuePriority.Urgent : Priority(item.Priority);

    public IssuePriority Priority(string? name) =>
        name is not null && _mapping.Priorities.TryGetValue(name, out var priority) ? priority : ImportMappingDefaults.ProposePriority(name);

    /// <summary>Hours: the source's estimate first, else points times the owner's factor, else none (ADR-019 Effort).</summary>
    public decimal? Effort(SourceItem item)
    {
        if (item.EstimateSeconds is { } seconds)
        {
            return EffortOfSeconds(seconds);
        }

        return item.Points is { } points ? EffortOfPoints(points) : null;
    }

    public static decimal EffortOfSeconds(long seconds) => Math.Round(seconds / 3600m, 2);

    /// <summary>Null without the owner's hours-per-point factor: points alone are no effort.</summary>
    public decimal? EffortOfPoints(decimal points) => _mapping.HoursPerPoint is { } factor ? points * factor : null;
}
