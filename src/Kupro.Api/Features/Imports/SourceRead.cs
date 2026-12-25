using Kupro.Api.Features.Issues;
using Kupro.Import.Snapshot;

namespace Kupro.Api.Features.Imports;

/// <summary>An item an earlier run imported, as the read and the fit see it.</summary>
internal sealed record KnownItem(IssueType Type, string Key, string Title, string? SourceParent, int? Level)
{
    /// <summary>The project its issue is in. A key with issues never changes, so the issue's own key says it.</summary>
    public string ProjectKey => Key[..Key.LastIndexOf('-')];
}

/// <summary>A checklist item an earlier run folded into a description.</summary>
internal sealed record KnownChecklist(ChecklistLine Line, string? SourceParent, int? Level);

/// <summary>An item earlier runs left out, kept so a delta still knows what is under it. <see cref="Epic"/> is set when it is an Epic the owner left out.</summary>
internal sealed record LeftOutItem(string? SourceParent, int? Level, EpicInfo? Epic);

/// <summary>An Epic as the owner recognises it. <see cref="Project"/> is the source's; <see cref="Open"/> is false once its state is Done or Canceled.</summary>
internal sealed record EpicInfo(string? Key, string Title, string? Project, string? Status, bool Open);

/// <summary>An item an earlier run imported whose issue was deleted in Kupro (task 060 §3). It stays away.</summary>
internal sealed record DeletedItem(string? SourceParent, int? Level);

/// <summary>What earlier runs of an import brought across, what they left out, and what was deleted since. Empty on a first run.</summary>
internal sealed record ImportTree(
    IReadOnlyDictionary<string, KnownItem> Items, IReadOnlyDictionary<string, KnownChecklist> Folded, IReadOnlyDictionary<string, LeftOutItem> LeftOut,
    IReadOnlyDictionary<string, DeletedItem> Deleted)
{
    public static ImportTree Empty { get; } = new(
        new Dictionary<string, KnownItem>(), new Dictionary<string, KnownChecklist>(), new Dictionary<string, LeftOutItem>(), new Dictionary<string, DeletedItem>());
}

/// <summary>An in-scope item's references: what its key becomes, and what people call it in the source.</summary>
internal sealed record ItemRef(string Id, string ProjectKey, string? Key, string? Url);

/// <summary>
/// One pass over a snapshot through the mapping, and the hierarchy fit of the result (ADR-019 Shape). The plan counts
/// it and the commit writes it, so what the owner previews is what gets written. Holds one small record per item.
/// </summary>
internal sealed class SourceRead
{
    private SourceRead(ImportTree tree, MappedSource source, bool counting) => (Tree, Source, _counting) = (tree, source, counting);

    /// <summary>Whether to fill what only a plan reads: <see cref="Skipped"/>, <see cref="ToReview"/> and <see cref="Hours"/>.</summary>
    private readonly bool _counting;

    public ImportTree Tree { get; }
    public MappedSource Source { get; }
    public FoldEnd Fold => Source.Fold;

    /// <summary>What the fit runs on: this snapshot's in-scope items, plus what earlier runs imported that it doesn't list.</summary>
    public List<FitInput> Kept { get; } = [];

    /// <summary>The snapshot's in-scope items.</summary>
    public HashSet<string> KeptIds { get; } = new(StringComparer.Ordinal);

    /// <summary>Out-of-scope items. Plan only.</summary>
    public List<string> Skipped { get; } = [];

    /// <summary>In-scope items whose status the owner should review. Plan only.</summary>
    public List<string> ToReview { get; } = [];

    /// <summary>Imported items a whole snapshot no longer has.</summary>
    public List<string> Deleted { get; } = [];

    /// <summary>In-scope items this snapshot lists whose issues were deleted in Kupro: skipped, with all that hangs off them.</summary>
    public List<(string Id, string? Key)> DeletedInKupro { get; } = [];

    /// <summary>New or moved items whose source parent is one of those, so they have no parent here.</summary>
    public List<string> UnderDeleted { get; } = [];

    public List<ItemRef> Refs { get; } = [];

    /// <summary>The project key each of the snapshot's in-scope items goes to.</summary>
    public Dictionary<string, string> ProjectOf { get; } = new(StringComparer.Ordinal);

    /// <summary>The source's whole tree, with what is under which Epic.</summary>
    public EpicTree Epics { get; private set; } = null!;

    /// <summary>Listed top-level items, for the plan's Epics.</summary>
    public Dictionary<string, EpicInfo> EpicInfos { get; } = new(StringComparer.Ordinal);

    /// <summary>Items under an Epic the owner left out, that Epic included.</summary>
    public HashSet<string> UnderLeftOut { get; } = new(StringComparer.Ordinal);

    /// <summary>What this snapshot lists and the import leaves out, to remember for the next delta. Empty unless the owner decided on an Epic.</summary>
    public Dictionary<string, LeftOutItem> LeftOut { get; } = new(StringComparer.Ordinal);

    /// <summary>Imported items the source moved to an Epic of another project since the last run. They keep their project and key.</summary>
    public List<string> MovedProject { get; } = [];

    /// <summary>Epics that appeared since the last run and nobody decided on: they go to the source project's own project.</summary>
    public List<string> NewEpics { get; } = [];
    public HashSet<ProjectTarget> Targets { get; } = [];
    public HashSet<(string SprintId, string ProjectKey)> Sprints { get; } = [];
    public Dictionary<string, ChecklistLine> ChecklistLines { get; } = new(StringComparer.Ordinal);

    /// <summary>Hours per target project key, over the snapshot's in-scope items that get an issue. Plan only.</summary>
    public Dictionary<string, decimal> Hours { get; } = new(StringComparer.Ordinal);

    public FitResult Fit { get; private set; } = null!;

    /// <summary>Items the run would create: in the fit and not imported before.</summary>
    public IEnumerable<ItemRef> New => Refs.Where(r => Fit.Items.ContainsKey(r.Id) && !Tree.Items.ContainsKey(r.Id));

    /// <summary>Repeated IDs count once: paged source searches can return an item twice, and scripts can write anything.</summary>
    /// <param name="counting">A plan: also fill what only it reads. A commit leaves it out, to hold less per item.</param>
    public static async Task<SourceRead> ReadAsync(SnapshotReader snapshot, MappedSource source, ImportTree tree, bool counting, CancellationToken ct)
    {
        var read = new SourceRead(tree, source, counting);
        var listed = new Dictionary<string, ListedItem>(StringComparer.Ordinal);
        int? top = null;
        await foreach (var item in snapshot.ReadItemsAsync(ct))
        {
            if (listed.ContainsKey(item.Id))
            {
                continue;
            }

            var entry = Listed(source, item, counting);
            listed.Add(item.Id, entry);

            // Which level is the top shows only at the end, so this keeps some that turn out not to be.
            if (item.Parent is null || entry.Input.Level >= (top ?? int.MinValue))
            {
                top = entry.Input.Level > (top ?? int.MinValue) ? entry.Input.Level : top;
                read.EpicInfos[item.Id] = new EpicInfo(item.Key, item.Title, item.Project, source.StatusName(item.Status), source.State(item) is not (IssueState.Done or IssueState.Canceled));
            }
        }

        // Only now, with every parent known, can an item's Epic be found.
        read.Epics = read.PlantTree(listed);

        // A checklist item's hours count only if the fit can't fold it and it stays an item.
        var checklistHours = new List<(string Id, string ProjectKey, decimal Hours)>();
        foreach (var (id, item) in listed)
        {
            var leftOut = read.Epics.PlaceOf(id).Epic is { } epic && source.SkipEpics.Contains(epic);
            if (leftOut && (item.InScope || source.SkipEpics.Contains(id)))
            {
                read.UnderLeftOut.Add(id);
            }

            if (!item.InScope || leftOut)
            {
                if (counting)
                {
                    read.Skipped.Add(id);
                }

                if (source.ByEpic)
                {
                    // Not the title of one deleted here; the tree knows it as deleted (task 060).
                    var info = source.SkipEpics.Contains(id) && !tree.Deleted.ContainsKey(id) ? read.EpicInfos.GetValueOrDefault(id) : null;
                    read.LeftOut[id] = new LeftOutItem(item.Input.Parent, item.Reads ? item.Input.Level : null, info);
                }

                continue;
            }

            if (tree.Deleted.ContainsKey(id))
            {
                read.DeletedInKupro.Add((id, item.Key));
                continue;
            }

            if (item.Input.Parent is { } above && tree.Deleted.ContainsKey(above)
                && !(tree.Items.TryGetValue(id, out var known) && known.SourceParent == above))
            {
                read.UnderDeleted.Add(id);
            }

            var target = read.Target(id, item.Project);
            var input = read.Placed(read.Shaped(item.Input), target.Key);
            read.Kept.Add(input);
            read.KeptIds.Add(id);
            read.Refs.Add(new ItemRef(id, target.Key, item.Key, item.Url));
            read.ProjectOf[id] = target.Key;
            read.Targets.Add(target);
            if (item.Review)
            {
                read.ToReview.Add(id);
            }

            if (input.Checklist)
            {
                read.ChecklistLines[id] = item.Line!;
                if (counting)
                {
                    checklistHours.Add((id, target.Key, item.Hours));
                }
            }
            else if (counting)
            {
                read.AddHours(target.Key, item.Hours);
            }

            if (item.Sprint is { } sprint)
            {
                read.Sprints.Add((sprint, target.Key));
            }

            read.NoteMove(id, item);
        }

        var projectKeys = read.Targets.Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var sprint in snapshot.Header.Sprints.Where(s => s.Project is not null))
        {
            // A sprint with no items yet still belongs to a project the import brings over. The commit makes none for a
            // project this run has nothing for, so the plan doesn't count it.
            if (source.Project(sprint.Project!).Key is var key && projectKeys.Contains(key))
            {
                read.Sprints.Add((sprint.Id, key));
            }
        }

        read.NoteNewEpics();
        // An item the read couldn't read is still in the source (task 061 B1).
        read.AddImportedTree([.. listed.Keys.Concat(snapshot.Header.Unread.Select(u => u.Id))], snapshot.Header.Partial);
        read.Fit = HierarchyFit.Run(read.Kept, source.Fold);
        foreach (var (id, projectKey, hours) in checklistHours.Where(c => read.Fit.Items.ContainsKey(c.Id)))
        {
            read.AddHours(projectKey, hours);
        }

        return read;
    }

    /// <summary>The little of an item the read needs once its place in the tree is known.</summary>
    private sealed record ListedItem(
        FitInput Input, string Project, string? Key, string? Url, bool Reads, bool InScope, bool Review, ChecklistLine? Line, decimal Hours, string? Sprint);

    private static ListedItem Listed(MappedSource source, SourceItem item, bool counting)
    {
        var input = source.Input(item);
        var inScope = source.InScope(item);
        return new ListedItem(
            input, item.Project, item.Key, item.Url, source.Reads(item), inScope,
            Review: counting && inScope && source.NeedsReview(item.Status),
            Line: input.Checklist ? new ChecklistLine(item.Title, source.State(item) is IssueState.Done or IssueState.Canceled) : null,
            Hours: counting && inScope ? source.Effort(item) ?? 0 : 0,
            item.Sprint);
    }

    /// <summary>The snapshot's tree over what earlier runs remember: a delta lists an item, not the parents that didn't change.</summary>
    private EpicTree PlantTree(Dictionary<string, ListedItem> listed)
    {
        var nodes = new Dictionary<string, TreeNode>(StringComparer.Ordinal);
        foreach (var (id, item) in Tree.LeftOut)
        {
            nodes[id] = new TreeNode(item.SourceParent, item.Level);
        }

        foreach (var (id, folded) in Tree.Folded)
        {
            nodes[id] = new TreeNode(folded.SourceParent, folded.Level);
        }

        foreach (var (id, deleted) in Tree.Deleted)
        {
            nodes[id] = new TreeNode(deleted.SourceParent, deleted.Level);
        }

        foreach (var (id, known) in Tree.Items)
        {
            nodes[id] = new TreeNode(known.SourceParent, known.Level);
        }

        foreach (var (id, item) in listed)
        {
            nodes[id] = new TreeNode(item.Input.Parent, item.Reads ? item.Input.Level : null);
        }

        // An Epic decided on before stays decided, also when the source has since put it under another one.
        bool Stays(string id) => !nodes.ContainsKey(id)
            || (Source.EpicProjects.TryGetValue(id, out var target) && Tree.Items.TryGetValue(id, out var known) && known.ProjectKey == target.Key)
            || Tree.LeftOut.GetValueOrDefault(id)?.Epic is not null
            || Tree.Deleted.ContainsKey(id);
        return new EpicTree(nodes, Source.EpicProjects.Keys.Concat(Source.SkipEpics).Where(Stays), Tree.Items.ContainsKey);
    }

    /// <summary>
    /// Where an item goes. An imported one stays in its project, whatever the source or the mapping says now. A new one
    /// follows its parents: to the project of the nearest imported item under an Epic's project, so a Task stays with its
    /// Story, else to that Epic's project, else to the source project's own.
    /// </summary>
    private ProjectTarget Target(string id, string sourceProject) =>
        Tree.Items.TryGetValue(id, out var known) ? new ProjectTarget(known.ProjectKey, known.ProjectKey, Existing: true) : TargetByTree(id, sourceProject);

    private ProjectTarget TargetByTree(string id, string sourceProject)
    {
        if (!Source.ByEpic)
        {
            return Source.Project(sourceProject);
        }

        var place = Epics.PlaceOf(id);
        var epic = place.Epic is { } e ? Source.EpicProjects.GetValueOrDefault(e) : null;
        return place.Holder is { } holder && Tree.Items[holder].ProjectKey is var held && (epic is not null || IsEpicProject(held))
            ? new ProjectTarget(held, held, Existing: true)
            : epic ?? Source.Project(sourceProject);
    }

    private bool IsEpicProject(string key) => Source.EpicProjects.Values.Any(t => t.Key == key);

    /// <summary>Says which Epic's project the item is in, for the fit: only an item that really is in it counts.</summary>
    private FitInput Placed(FitInput input, string projectKey)
    {
        if (!Source.ByEpic || !IsEpicProject(projectKey))
        {
            return input;
        }

        var epic = Epics.PlaceOf(input.Id).Epic is { } above && Source.EpicProjects.GetValueOrDefault(above)?.Key == projectKey
            ? above
            : Source.EpicProjects.First(t => t.Value.Key == projectKey).Key;
        return input with { Epic = epic, Rank = Epics.RankOf(input.Id) };
    }

    /// <summary>An imported item the source put under something else, where a new item would go to another project.</summary>
    private void NoteMove(string id, ListedItem item)
    {
        if (Source.ByEpic && Tree.Items.TryGetValue(id, out var known) && !string.Equals(known.SourceParent, item.Input.Parent, StringComparison.Ordinal)
            && TargetByTree(id, item.Project).Key != known.ProjectKey)
        {
            MovedProject.Add(id);
        }
    }

    private void NoteNewEpics()
    {
        if (Source.ByEpic && Tree.Items.Count > 0)
        {
            // Without source levels a root with nothing under it is only an item, as in the plan's Epics.
            var parents = Kept.Any(i => i.Level is not null) ? null : Kept.Select(i => i.Parent).OfType<string>().ToHashSet(StringComparer.Ordinal);
            NewEpics.AddRange(Epics.Offered.Where(id => KeptIds.Contains(id) && EpicInfos.ContainsKey(id) && !Tree.Items.ContainsKey(id) && !Source.EpicProjects.ContainsKey(id)
                    && parents?.Contains(id) != false)
                .Order(StringComparer.Ordinal));
        }
    }

    private void AddHours(string projectKey, decimal hours) => Hours[projectKey] = Hours.GetValueOrDefault(projectKey) + hours;

    /// <summary>An item already imported keeps the shape it has in Kupro, whatever the mapping and the fold say now (ADR-019 Shape).</summary>
    private FitInput Shaped(FitInput input) =>
        Tree.Items.TryGetValue(input.Id, out var known) ? input with { Type = known.Type, Level = input.Level ?? known.Level, Checklist = false, Fixed = true }
        : Tree.Folded.TryGetValue(input.Id, out var folded) ? input with { Level = input.Level ?? folded.Level, Checklist = true }
        : input;

    /// <summary>What earlier runs imported and this snapshot doesn't list, so a new child finds its parent and a holder keeps its checklist.</summary>
    private void AddImportedTree(HashSet<string> seen, bool partial)
    {
        foreach (var (id, known) in Tree.Items.Where(k => !KeptIds.Contains(k.Key)))
        {
            Kept.Add(Placed(new FitInput(id, known.Type, known.SourceParent, known.Level, Fixed: true), known.ProjectKey));
        }

        foreach (var (id, folded) in Tree.Folded.Where(k => !KeptIds.Contains(k.Key)))
        {
            Kept.Add(new FitInput(id, IssueType.Task, folded.SourceParent, folded.Level, Checklist: true));
            ChecklistLines[id] = folded.Line;
        }

        if (!partial)
        {
            Deleted.AddRange(Tree.Items.Keys.Where(id => !seen.Contains(id)).Order(StringComparer.Ordinal));
        }
    }
}
