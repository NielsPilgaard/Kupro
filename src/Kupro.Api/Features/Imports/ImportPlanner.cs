using System.Globalization;
using Kupro.Api.Features.Plan;
using Kupro.Import.Snapshot;

namespace Kupro.Api.Features.Imports;

/// <summary>A real item behind a count, so the owner sees examples and not only numbers.</summary>
public sealed record PlanSample(string SourceId, string? Key, string Title);

public sealed record PlanCount(int Count, IReadOnlyList<PlanSample> Samples)
{
    public static PlanCount None { get; } = new(0, []);
}

/// <summary>
/// Hours the import brings into a project, to compare against <see cref="Capacity"/>: an existing project's, or the one the
/// source brings for a project the import creates.
/// </summary>
public sealed record PlanProjectEffort(string Project, decimal Hours, IReadOnlyList<CapacityEntry> Capacity);

/// <summary>A source version with a date that becomes a milestone of a project.</summary>
/// <param name="Project">The Kupro project's key.</param>
public sealed record ImportMilestone(string Project, string Name, DateOnly Date);

/// <summary>What one <see cref="FoldEnd"/> would do to a four-level source; the wizard shows both side by side.</summary>
public sealed record FoldCounts(int Reparented, int Promoted, int FoldedTops);

/// <summary>
/// A top-level item of a four-level source that can become a project of its own (<see cref="ImportMapping.EpicProjects"/>)
/// or be left out (<see cref="ImportScope.SkipEpics"/>): Azure DevOps Epics, Jira Initiatives.
/// </summary>
/// <param name="Key">The source's key; null for one this snapshot doesn't list.</param>
/// <param name="Project">The source project it is in; null when not known any more.</param>
/// <param name="Status">The source's status name.</param>
/// <param name="Open">Listed, and its mapped state isn't Done or Canceled.</param>
/// <param name="Items">Items under it that the import reads, at any depth.</param>
/// <param name="Imported">Already in Kupro: what is under it keeps its project, and a choice made now counts for new items.</param>
public sealed record PlanEpic(string SourceId, string? Key, string Title, string? Project, string? Status, bool Open, int Items, bool Imported);

/// <summary>The dry run's result (ADR-019 Pipeline), stored as an <see cref="ImportRun"/>'s report.</summary>
public sealed record ImportPlan
{
    public required int Items { get; init; }
    public required PlanCount Create { get; init; }
    public required PlanCount Update { get; init; }
    public required PlanCount SkippedByScope { get; init; }
    public required PlanCount Reparented { get; init; }
    public required PlanCount Promoted { get; init; }
    public required PlanCount FoldedChecklists { get; init; }
    public required PlanCount StatusesToReview { get; init; }

    /// <summary>Items in a parent loop, which become roots. Only a hand-made snapshot has these.</summary>
    public required PlanCount ParentLoops { get; init; }

    public required int Comments { get; init; }
    public required int Attachments { get; init; }
    public required long AttachmentBytes { get; init; }

    /// <summary>Attachments whose source doesn't give a size; <see cref="AttachmentBytes"/> leaves them out.</summary>
    public required int AttachmentsOfUnknownSize { get; init; }

    public required int Changes { get; init; }

    /// <summary>Worklogs a commit would write as time entries: time registration is on and someone not skipped logged them (ADR-021 Import).</summary>
    public int Worklogs { get; init; }

    /// <summary>Worklogs that stay summed in the details block: time registration is off, or someone skipped or nobody logged them.</summary>
    public int WorklogsSummed { get; init; }

    /// <summary>
    /// Days on which one person's new entries add up to more than 24 hours. They are kept as the source recorded them;
    /// a sample's title is the person and the day.
    /// </summary>
    public PlanCount LongDays { get; init; } = PlanCount.None;

    public required decimal EffortHours { get; init; }
    public required bool FourLevels { get; init; }

    /// <summary>Only for a four-level source.</summary>
    public FoldCounts? FoldBottom { get; init; }

    public FoldCounts? FoldTop { get; init; }

    /// <summary>Only for a four-level source: real branches and where they land under each fold.</summary>
    public HierarchySample? Sample { get; init; }

    /// <summary>
    /// Only for a four-level source, also when no four levels are left once Epics become projects: what the owner can
    /// decide on, open ones first, then the largest; at most <see cref="ImportPlanner.MaxEpics"/>.
    /// </summary>
    public IReadOnlyList<PlanEpic> Epics { get; init; } = [];

    /// <summary>Epics that appeared since the last run and nobody decided on. They go to the source project's own project.</summary>
    public PlanCount NewEpics { get; init; } = PlanCount.None;

    /// <summary>Imported items the source moved to another project's Epic since the last run. They keep their project and key.</summary>
    public PlanCount MovedProject { get; init; } = PlanCount.None;

    /// <summary>Fields both sides changed, carried over or new. The source's <see cref="PlanSample.SourceId"/> is the field here.</summary>
    public PlanCount Conflicts { get; init; } = PlanCount.None;

    /// <summary>Items whose source number is taken: they get the next free one and keep their key as an alias.</summary>
    public PlanCount KeysTaken { get; init; } = PlanCount.None;

    /// <summary>Imported items a whole snapshot no longer has. They are left alone.</summary>
    public PlanCount DeletedInSource { get; init; } = PlanCount.None;

    /// <summary>Items whose issues were deleted in Kupro. They stay away, with their comments, files and time.</summary>
    public PlanCount DeletedInKupro { get; init; } = PlanCount.None;

    /// <summary>Items whose source parent was deleted in Kupro. They have no parent.</summary>
    public PlanCount UnderDeleted { get; init; } = PlanCount.None;

    /// <summary>Items the read found but couldn't read (task 061 B1). They are left out; the next run reads them again.</summary>
    public PlanCount Unread { get; init; } = PlanCount.None;

    /// <summary>Project keys another project uses. The run would fail until the mapping picks another key or that project.</summary>
    public IReadOnlyList<string> ProjectKeysTaken { get; init; } = [];

    /// <summary>Existing projects the mapping targets that aren't there. The run would fail on these too.</summary>
    public IReadOnlyList<string> ProjectsMissing { get; init; } = [];

    public int LabelsToCreate { get; init; }
    public int SprintsToCreate { get; init; }
    public int MilestonesToCreate { get; init; }

    /// <summary>The first of the milestones to create, earliest date first; at most 100.</summary>
    public IReadOnlyList<ImportMilestone> Milestones { get; init; } = [];

    public IReadOnlyList<PlanProjectEffort> EffortByProject { get; init; } = [];

    /// <summary>Imported items whose shape would differ under the current fold and mapping. They keep the shape they have.</summary>
    public int ShapesDiffer { get; init; }
}

/// <summary>Records an earlier run already wrote, so a plan counts only the history a commit would still write.</summary>
/// <param name="DoneAsync">Of a record kind (<see cref="ImportedKinds"/>), the source IDs among these that are written.</param>
/// <param name="ChangeMarks">Per item, the newest change replayed (<see cref="Mark"/>).</param>
internal sealed record ImportedHistory(
    Func<string, IReadOnlyCollection<string>, Task<HashSet<string>>> DoneAsync, IReadOnlyDictionary<string, string> ChangeMarks)
{
    public static ImportedHistory None { get; } = new((_, _) => Task.FromResult(new HashSet<string>(StringComparer.Ordinal)), new Dictionary<string, string>());

    /// <summary>Sorts by time, then ID: the newest change an item has had replayed. UTC round-trip text sorts by time.</summary>
    public static string Mark(SourceChange change) => $"{change.At.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)}|{change.Id}";

    /// <summary>An earlier run replayed this change already.</summary>
    public bool Seen(SourceChange change) => Seen(ChangeMarks, change);

    /// <summary>An earlier run replayed this change already, by <paramref name="marks"/> (<see cref="ChangeMarks"/>).</summary>
    public static bool Seen(IReadOnlyDictionary<string, string> marks, SourceChange change) =>
        marks.TryGetValue(change.Item, out var mark) && string.CompareOrdinal(Mark(change), mark) <= 0;
}

/// <summary>
/// Counts a <see cref="SourceRead"/> without writing anything, so re-planning after a mapping edit doesn't read the
/// source. Streams the snapshot; only one small record per item stays in memory.
/// </summary>
public static class ImportPlanner
{
    public const int MaxEpics = 500;
    public const int MaxMilestones = 100;
    private const int MaxSamples = 5;
    private const int HistoryChunk = 2000;

    /// <summary>A first run's plan: nothing imported yet.</summary>
    public static async Task<ImportPlan> PlanAsync(SnapshotReader snapshot, ImportMapping mapping, DateTimeOffset now, CancellationToken ct)
    {
        var read = await SourceRead.ReadAsync(snapshot, new MappedSource(snapshot.Header, mapping, now), ImportTree.Empty, counting: true, ct);
        return await PlanAsync(snapshot, read, ImportedHistory.None, [], ct);
    }

    /// <param name="keysTaken">Items whose source number another issue in the workspace has.</param>
    internal static async Task<ImportPlan> PlanAsync(
        SnapshotReader snapshot, SourceRead read, ImportedHistory history, IReadOnlyList<string> keysTaken, CancellationToken ct)
    {
        var fit = read.Fit;
        var created = read.New.Select(r => r.Id).ToList();

        // Only items in this snapshot move; one rebuilt from an earlier run already sits under its fitted parent.
        List<string> reparented = [.. fit.Reparented.Where(read.KeptIds.Contains)];
        var (comments, attachments, bytes, unknownSize, changes) = await CountHistoryAsync(snapshot, fit, history, ct);

        var bottom = fit.FourLevels ? HierarchyFit.Run(read.Kept, FoldEnd.Bottom) : null;
        var top = fit.FourLevels ? HierarchyFit.Run(read.Kept, FoldEnd.Top) : null;
        var branch = bottom is null ? [] : HierarchySampler.Pick([.. read.Kept.Where(i => i.Epic is null)], bottom, read.KeptIds);

        var samples = await SampleAsync(
            snapshot, [created, read.Skipped, reparented, fit.Promoted, [.. fit.Checklists.Select(c => c.Item)], read.ToReview, fit.Cycles, keysTaken, read.NewEpics, read.MovedProject, read.UnderDeleted], branch, ct);
        PlanCount Count(IReadOnlyList<string> ids) =>
            new(ids.Count, [.. ids.Take(MaxSamples).Where(samples.ContainsKey).Select(id => new PlanSample(id, samples[id].Key, samples[id].Title))]);

        return new ImportPlan
        {
            Items = read.KeptIds.Count + read.Skipped.Count + read.DeletedInKupro.Count,
            Create = Count(created),

            // Which imported items change takes a re-run's comparison against the workspace; ImportCommit adds it.
            Update = PlanCount.None,
            SkippedByScope = Count(read.Skipped),
            Reparented = Count(reparented),
            Promoted = Count(fit.Promoted),
            FoldedChecklists = Count([.. fit.Checklists.Select(c => c.Item)]),
            StatusesToReview = Count(read.ToReview),
            ParentLoops = Count(fit.Cycles),
            KeysTaken = Count(keysTaken),
            Epics = Epics(read),
            NewEpics = Count(read.NewEpics),
            MovedProject = Count(read.MovedProject),
            UnderDeleted = Count(read.UnderDeleted),
            Comments = comments,
            Attachments = attachments,
            AttachmentBytes = bytes,
            AttachmentsOfUnknownSize = unknownSize,
            Changes = changes,
            EffortHours = read.Hours.Values.Sum(),
            FourLevels = fit.FourLevels,
            FoldBottom = bottom is null ? null : Fold(bottom),
            FoldTop = top is null ? null : Fold(top),
            Sample = bottom is null || top is null ? null : Sample(snapshot.Header, read, branch, samples, keysTaken, bottom, top),
            ShapesDiffer = Differing(read.Kept, read.Fold, fit),
            Unread = Unread(snapshot.Header),
        };
    }

    internal static PlanCount Unread(SnapshotHeader header) =>
        new(header.Unread.Count, [.. header.Unread.Take(MaxSamples).Select(u => new PlanSample(u.Id, u.Key, u.Title ?? ""))]);

    private static List<PlanEpic> Epics(SourceRead read)
    {
        if (!read.Epics.FourLevels)
        {
            return [];
        }

        var tree = read.Tree;
        var under = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var id in read.KeptIds.Concat(read.UnderLeftOut).Concat(tree.Items.Keys).Distinct(StringComparer.Ordinal))
        {
            if (read.Epics.PlaceOf(id).Epic is { } epic && epic != id)
            {
                under[epic] = under.GetValueOrDefault(epic) + 1;
            }
        }

        bool Decided(string id) => read.Source.EpicProjects.ContainsKey(id) || read.Source.SkipEpics.Contains(id);
        bool Shown(string id) => read.KeptIds.Contains(id) || read.UnderLeftOut.Contains(id) || tree.Items.ContainsKey(id) || tree.LeftOut.GetValueOrDefault(id)?.Epic is not null;

        // Without source levels every root counts as one, and a root with nothing under it is only an item.
        var byLevel = read.Kept.Any(i => i.Level is not null);
        return [.. read.Epics.Offered.Union(read.Source.EpicProjects.Keys).Union(read.Source.SkipEpics)
            .Where(id => Shown(id) && (byLevel || Decided(id) || under.ContainsKey(id)))
            .Select(id =>
            {
                var known = tree.Items.GetValueOrDefault(id);
                var info = read.EpicInfos.GetValueOrDefault(id) ?? tree.LeftOut.GetValueOrDefault(id)?.Epic;
                // The plan is stored, and a deleted issue leaves its key and never its title (task 060).
                var title = tree.Deleted.ContainsKey(id) ? info?.Key : info?.Title ?? known?.Title;
                return new PlanEpic(
                    id, info?.Key, title ?? id, info?.Project, info?.Status, info?.Open ?? false, under.GetValueOrDefault(id), known is not null);
            })
            // Decided ones always fit; the order shown doesn't follow the decisions, so a row stays put when it gets one.
            .OrderByDescending(e => Decided(e.SourceId)).ThenByDescending(e => e.Open).ThenByDescending(e => e.Items)
            .Take(MaxEpics)
            .OrderByDescending(e => e.Open).ThenByDescending(e => e.Items).ThenBy(e => e.SourceId, StringComparer.Ordinal)];
    }

    /// <summary>Imported items that would land elsewhere if they were imported today.</summary>
    private static int Differing(List<FitInput> items, FoldEnd end, FitResult fit)
    {
        if (!items.Any(i => i.Fixed))
        {
            return 0;
        }

        var free = HierarchyFit.Run(items.Select(i => i with { Fixed = false }), end);
        return items.Count(i => i.Fixed && free.Items.TryGetValue(i.Id, out var would) && fit.Items.TryGetValue(i.Id, out var has)
            && (would.Type != has.Type || would.Parent != has.Parent));
    }

    private static FoldCounts Fold(FitResult fit) => new(fit.Reparented.Count, fit.Promoted.Count, fit.FoldedTops.Count);

    private static HierarchySample Sample(
        SnapshotHeader header, SourceRead read, List<string> branch, Dictionary<string, SourceItem> items, IReadOnlyList<string> keysTaken, FitResult bottom, FitResult top)
    {
        var types = header.ItemTypes.DistinctBy(t => t.Id).ToDictionary(t => t.Id, t => t.Name, StringComparer.Ordinal);
        var wanted = branch.Except(keysTaken).ToHashSet(StringComparer.Ordinal);
        var keys = read.Refs
            .Where(r => wanted.Contains(r.Id) && ImportCommit.SourceNumber(r.Key) is not null)
            .DistinctBy(r => r.Id)
            .ToDictionary(r => r.Id, r => $"{r.ProjectKey}-{ImportCommit.SourceNumber(r.Key)}", StringComparer.Ordinal);
        return HierarchySampler.Build(branch, read.Kept, items, types, read.Source.State, keys, bottom, top);
    }

    /// <summary>The history a commit would still write: records of items that get an issue, less what earlier runs wrote.</summary>
    private static async Task<(int Comments, int Attachments, long Bytes, int UnknownSize, int Changes)> CountHistoryAsync(
        SnapshotReader snapshot, FitResult fit, ImportedHistory history, CancellationToken ct)
    {
        var comments = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var chunk in snapshot.ReadCommentsAsync(ct).Where(c => seen.Add(c.Id) && fit.HolderOf(c.Item) is not null).Chunk(HistoryChunk).WithCancellation(ct))
        {
            var done = await history.DoneAsync(ImportedKinds.Comment, [.. chunk.Select(c => c.Id)]);
            comments += chunk.Count(c => !done.Contains(c.Id));
        }

        var (attachments, bytes, unknownSize) = (0, 0L, 0);
        seen.Clear();
        await foreach (var chunk in snapshot.ReadAttachmentsAsync(ct).Where(a => seen.Add(a.Id) && fit.HolderOf(a.Item) is not null).Chunk(HistoryChunk).WithCancellation(ct))
        {
            var done = await history.DoneAsync(ImportedKinds.Attachment, [.. chunk.Select(a => a.Id)]);
            foreach (var attachment in chunk.Where(a => !done.Contains(a.Id)))
            {
                attachments++;
                bytes += attachment.Size ?? 0;
                unknownSize += attachment.Size is null ? 1 : 0;
            }
        }

        // Folded checklist items have no issue of their own to replay changes on.
        var changes = await snapshot.ReadChangesAsync(ct).CountAsync(c => fit.Items.ContainsKey(c.Item) && !history.Seen(c), ct);
        return (comments, attachments, bytes, unknownSize, changes);
    }

    /// <summary>A second pass for the sampled items only: keeping every item would hold the whole source in memory.</summary>
    /// <param name="branch">The hierarchy sample's IDs, read whole.</param>
    private static async Task<Dictionary<string, SourceItem>> SampleAsync(
        SnapshotReader snapshot, IReadOnlyList<IReadOnlyList<string>> counts, IReadOnlyList<string> branch, CancellationToken ct)
    {
        var wanted = counts.SelectMany(ids => ids.Take(MaxSamples)).Concat(branch).ToHashSet(StringComparer.Ordinal);
        var samples = new Dictionary<string, SourceItem>(wanted.Count, StringComparer.Ordinal);
        await foreach (var item in snapshot.ReadItemsAsync(ct))
        {
            if (wanted.Contains(item.Id))
            {
                samples.TryAdd(item.Id, item);
            }
        }

        return samples;
    }
}
