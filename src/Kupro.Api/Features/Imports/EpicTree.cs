namespace Kupro.Api.Features.Imports;

/// <summary>An item's place in the source, for every item a run lists or remembers. <see cref="Level"/> is null for a type the import leaves out.</summary>
internal sealed record TreeNode(string? Parent, int? Level);

/// <summary>
/// Where an item sits under the source's top-level items ("Epics": Azure DevOps Epics, Jira Initiatives).
/// </summary>
/// <param name="Epic">The nearest Epic at or above the item; null when there is none.</param>
/// <param name="Holder">The nearest item above it, below that Epic, that an earlier run imported.</param>
/// <param name="Depth">Steps below <paramref name="Epic"/>, or below the root when there is none.</param>
internal sealed record EpicPlace(string? Epic, string? Holder, int Depth)
{
    public static EpicPlace Root { get; } = new(null, null, 0);
}

/// <summary>
/// The source's whole parent tree, seen as Epics and what is under them (ADR-019 Epics as projects). Pure, and built
/// from one small record per item: items stream in any order, so no item's project is known until all are read.
/// </summary>
internal sealed class EpicTree
{
    private const int FourLevelHeight = 4;

    private readonly IReadOnlyDictionary<string, TreeNode> _nodes;
    private readonly Func<string, bool> _imported;
    private readonly List<int> _levels;
    private readonly HashSet<string> _epics;
    private readonly Dictionary<string, EpicPlace> _places;

    /// <param name="decided">Items the mapping decides on that count as an Epic whatever the tree says now.</param>
    /// <param name="imported">Whether an earlier run imported the item.</param>
    public EpicTree(IReadOnlyDictionary<string, TreeNode> nodes, IEnumerable<string> decided, Func<string, bool> imported)
    {
        _nodes = nodes;
        _imported = imported;
        _levels = [.. nodes.Values.Select(n => n.Level).OfType<int>().Distinct().OrderDescending()];
        _epics = nodes.Keys.Where(id => IsTop(id) && !HasTopAbove(id)).ToHashSet(StringComparer.Ordinal);
        Offered = [.. _epics];
        _epics.UnionWith(decided);

        _places = new Dictionary<string, EpicPlace>(nodes.Count, StringComparer.Ordinal);
        foreach (var id in nodes.Keys)
        {
            PlaceOf(id);
        }

        FourLevels = _levels.Count >= FourLevelHeight || _places.Values.Any(p => p.Depth >= FourLevelHeight - 1);
    }

    /// <summary>Top-level items with no top-level item above them: the ones that can become projects.</summary>
    public IReadOnlyCollection<string> Offered { get; }

    /// <summary>The source has more levels than Kupro, counted over everything read, whatever becomes a project.</summary>
    public bool FourLevels { get; }

    public EpicPlace PlaceOf(string id)
    {
        var path = new Stack<string>();
        EpicPlace? place;
        var at = id;
        while (!_places.TryGetValue(at, out place))
        {
            if (_epics.Contains(at))
            {
                _places[at] = place = new EpicPlace(at, null, 0);
                break;
            }

            // Stands until the walk unwinds, so a parent loop (only a hand-made snapshot has one) ends here.
            _places[at] = EpicPlace.Root;
            if (_nodes.GetValueOrDefault(at)?.Parent is not { } parent || (!_nodes.ContainsKey(parent) && !_epics.Contains(parent)))
            {
                place = EpicPlace.Root;
                break;
            }

            path.Push(at);
            at = parent;
        }

        while (path.TryPop(out var child))
        {
            place = place with { Depth = place.Depth + 1, Holder = at != place.Epic && _imported(at) ? at : place.Holder };
            _places[child] = place;
            at = child;
        }

        return place;
    }

    /// <summary>
    /// Levels below an Epic: by the source's own level when the type has one, so a Story right under an Epic is still a
    /// Story, else by steps in the tree.
    /// </summary>
    public int RankOf(string id)
    {
        var place = PlaceOf(id);
        return place.Epic == id ? 0
            : _nodes.GetValueOrDefault(id)?.Level is { } level ? Math.Max(1, _levels.IndexOf(level))
            : place.Depth;
    }

    /// <summary>The source's highest level; in a source without levels, an item with nothing above it.</summary>
    private bool IsTop(string id) =>
        _nodes.GetValueOrDefault(id) is { } node && (_levels.Count > 0 ? node.Level == _levels[0] : node.Parent is null || !_nodes.ContainsKey(node.Parent));

    private bool HasTopAbove(string id)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { id };
        for (var at = _nodes[id].Parent; at is not null && seen.Add(at); at = _nodes.GetValueOrDefault(at)?.Parent)
        {
            if (IsTop(at))
            {
                return true;
            }
        }

        return false;
    }
}
