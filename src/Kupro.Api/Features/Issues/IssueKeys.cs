using Kupro.Api.Data;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Sprints;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Issues;

/// <summary>The issue a key led to, with the key it has in Kupro.</summary>
public sealed record FoundIssue(Guid Id, string Key, IssueType Type);

/// <summary>What the asked-for keys led to.</summary>
public sealed class FoundIssues(IReadOnlyDictionary<string, FoundIssue> byAsked)
{
    /// <summary>The issue <paramref name="asked"/> leads to, written as it was asked for.</summary>
    public FoundIssue? Find(string? asked) => asked is null ? null : byAsked.GetValueOrDefault(asked.Trim());

    /// <summary>Each issue once, in the order asked.</summary>
    public IReadOnlyList<FoundIssue> All { get; } = [.. byAsked.Values.DistinctBy(i => i.Id)];
}

/// <summary>
/// The one place that turns what someone typed into an issue: a key, or a source reference an import kept as an alias
/// (<c>PROJ-123</c> from Jira, <c>#4567</c>, a source URL; ADR-019 Keys). The alias answers with the issue itself, not a
/// redirect. Every operation that takes an issue key looks it up here (task 086).
/// </summary>
public static class IssueKeys
{
    /// <summary>The longest reference an import keeps, so the longest key a request can hold.</summary>
    public const int MaxLength = 512;

    /// <summary>
    /// The issues <paramref name="asked"/> lead to; nulls are skipped. A real key wins over an alias, also after its issue
    /// was deleted: it must never lead to another issue (task 060). One query for real keys, two more when some aren't,
    /// however many keys.
    /// </summary>
    public static async Task<FoundIssues> FindAsync(KuproDbContext db, IEnumerable<string?> asked, CancellationToken ct)
    {
        var wanted = asked.OfType<string>().Select(k => k.Trim()).Where(k => k.Length > 0).Distinct().ToList();
        if (wanted.Count == 0)
        {
            return new FoundIssues(new Dictionary<string, FoundIssue>());
        }

        var upper = wanted.Select(k => k.ToUpperInvariant()).Distinct().ToList();
        var issues = await db.Issues.AsNoTracking().Where(i => upper.Contains(i.Key))
            .Select(i => new FoundIssue(i.Id, i.Key, i.Type)).ToDictionaryAsync(i => i.Key, StringComparer.Ordinal, ct);

        var rest = wanted.Where(v => !issues.ContainsKey(v.ToUpperInvariant())).ToList();
        var aliases = rest.Count == 0 ? [] : await AliasesAsync(db, rest, ct);

        var found = new Dictionary<string, FoundIssue>(StringComparer.Ordinal);
        foreach (var value in wanted)
        {
            if (issues.TryGetValue(value.ToUpperInvariant(), out var issue) || aliases.TryGetValue(value, out issue))
            {
                found[value] = issue;
            }
        }

        return new FoundIssues(found);
    }

    /// <summary>The issue a key leads to, or <see cref="MissingAsync"/>'s answer.</summary>
    public static async Task<IssueResult<FoundIssue>> FindOneAsync(KuproDbContext db, string key, CancellationToken ct) =>
        (await FindAsync(db, [key], ct)).Find(key) is { } found ? found : await MissingAsync(db, key, ct);

    /// <summary>The answer for a key that leads nowhere. If the issue was deleted, it says by whom and when.</summary>
    public static async Task<IssueError> MissingAsync(KuproDbContext db, string key, CancellationToken ct)
    {
        var normalized = key.Trim().ToUpperInvariant();
        var trace = await db.IssueDeletions.AsNoTracking().Where(d => d.Key == normalized)
            .OrderByDescending(d => d.DeletedAt).FirstOrDefaultAsync(ct);
        if (trace is null)
        {
            return IssueError.NotFound(key);
        }

        var by = (await MemberRefs.ByIdAsync(db, [trace.DeletedById], ct))[trace.DeletedById];
        return IssueError.NotFound(key) with
        {
            Detail = $"{trace.Key} was deleted by {by.Name} on {SprintService.LocalDay(trace.DeletedAt):yyyy-MM-dd}.",
            Deletion = new IssueDeletionTrace(trace.Key, by, trace.Via, trace.DeletedAt),
        };
    }

    /// <summary>The issues behind source references, by the value asked for.</summary>
    private static async Task<Dictionary<string, FoundIssue>> AliasesAsync(KuproDbContext db, List<string> asked, CancellationToken ct)
    {
        // Aliases are stored as the source wrote them; a typed key may differ in case.
        var candidates = asked.SelectMany(Spellings).Distinct().ToList();
        var aliases = await db.IssueAliases.AsNoTracking().Where(a => candidates.Contains(a.Alias))
            .Join(db.Issues, a => a.IssueId, i => i.Id, (a, i) => new { a.Alias, Issue = new FoundIssue(i.Id, i.Key, i.Type) })
            .ToDictionaryAsync(a => a.Alias, a => a.Issue, StringComparer.Ordinal, ct);
        if (aliases.Count == 0)
        {
            return [];
        }

        var deleted = (await db.IssueDeletions.AsNoTracking().Where(d => candidates.Contains(d.Key)).Select(d => d.Key).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var found = new Dictionary<string, FoundIssue>(StringComparer.Ordinal);
        foreach (var value in asked.Where(v => !deleted.Contains(v.ToUpperInvariant())))
        {
            if (Spellings(value).FirstOrDefault(aliases.ContainsKey) is { } alias)
            {
                found[value] = aliases[alias];
            }
        }

        return found;
    }

    /// <summary>How a source may have written it. Routing leaves the slash of <c>owner/repo#89</c> encoded in a path.</summary>
    private static IEnumerable<string> Spellings(string asked)
    {
        var decoded = asked.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase);
        return [asked, decoded, decoded.ToUpperInvariant(), decoded.ToLowerInvariant()];
    }
}
