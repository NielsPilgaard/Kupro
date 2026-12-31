using Kupro.Api.Common;
using Kupro.Api.Data;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Meetings;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Issues;

/// <summary>Description versions (task 091, ADR-008): reading old ones, and refusing a write based on one.</summary>
public sealed partial class IssueService
{
    /// <summary>The description at <paramref name="version"/> (default the current one), or the next one kept when that one was dropped.</summary>
    public async Task<IssueResult<IssueVersionResponse>> GetVersionAsync(string key, int? version, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var current = await CurrentAsync(db, key, ct);
        if (current.Error is { } error)
        {
            return error;
        }

        var issue = current.Value!;
        var asked = version ?? issue.Version;
        if (OutOfRange(issue, asked) is { } outOfRange)
        {
            return outOfRange;
        }

        var text = await KeptAsync(db, issue, asked, ct);
        var by = text.WrittenById is { } writer ? (await MemberRefs.ByIdAsync(db, [writer], ct))[writer] : null;
        return new IssueVersionResponse(issue.Key, text.Number, issue.Version, text.Body, by, text.Via, text.WrittenAt);
    }

    /// <summary>What changed between two versions; <paramref name="to"/> defaults to the current one.</summary>
    public async Task<IssueResult<IssueDiffResponse>> DiffAsync(string key, int from, int? to, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var current = await CurrentAsync(db, key, ct);
        if (current.Error is { } error)
        {
            return error;
        }

        var issue = current.Value!;
        if ((OutOfRange(issue, from) ?? OutOfRange(issue, to ?? issue.Version)) is { } outOfRange)
        {
            return outOfRange;
        }

        var (older, newer) = (await KeptAsync(db, issue, from, ct), await KeptAsync(db, issue, to ?? issue.Version, ct));
        return new IssueDiffResponse(issue.Key, older.Number, newer.Number, issue.Version, Diff(issue.Key, older, newer));
    }

    /// <summary>What changed from a version to the text in <paramref name="issue"/>, also when someone has saved a newer one since it was read.</summary>
    internal async Task<IssueResult<IssueDiffResponse>> DiffToAsync(IssueDetail issue, int from, CancellationToken ct)
    {
        var shown = new CurrentText(issue.Id, issue.Key, issue.Version, issue.Description, null, null, null);
        if (OutOfRange(shown, from) is { } outOfRange)
        {
            return outOfRange;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var older = await KeptAsync(db, shown, from, ct);
        return new IssueDiffResponse(issue.Key, older.Number, issue.Version, issue.Version, Diff(issue.Key, older, shown.AsVersion()));
    }

    /// <summary>The description an update leaves, or why it can't: based on an old version, or edits that don't fit.</summary>
    private static async Task<IssueResult<string>> DescriptionAfterAsync(
        KuproDbContext db, Issue issue, UpdateIssueRequest change, HashSet<IssueField> clear, CancellationToken ct)
    {
        if (change.IfVersion is { } expected && expected != issue.DescriptionVersion)
        {
            return await ChangedSinceAsync(db, CurrentText.Of(issue), expected, ct);
        }

        var clears = clear.Contains(IssueField.Description);
        if (change.DescriptionEdits is not { Count: > 0 } edits)
        {
            return new IssueResult<string>(clears ? null : change.Description ?? issue.Description, null);
        }

        return clears || change.Description is not null
            ? new IssueError("invalid_description_change", "Send either descriptionEdits, or a whole description (or clear it), not both.")
            : DescriptionRules.Apply(issue.Description, edits);
    }

    private static async Task<IssueError> ChangedSinceAsync(KuproDbContext db, CurrentText issue, int expected, CancellationToken ct)
    {
        if (OutOfRange(issue, expected) is { } outOfRange)
        {
            return outOfRange;
        }

        var had = await KeptAsync(db, issue, expected, ct);

        // Two sessions of one person replace each other's text within minutes, and those texts aren't kept. A diff from a
        // later one would leave out what changed before it, and the writer would undo that without knowing.
        var diff = had.Number == expected ? Diff(issue.Key, had, issue.AsVersion()) : "";
        var next = diff.Length > 0 ? "Work the change since into yours" : $"There is no diff from version {expected}, so work yours into the whole current text";
        return new IssueError("description_changed", $"{issue.Key}'s description is at version {issue.Version}, not {expected}. {next}, then send ifVersion {issue.Version}.")
        {
            DescriptionChange = new DescriptionChange(issue.Version, expected, diff, diff.Length > 0 ? null : issue.Body),
        };
    }

    /// <summary>
    /// The current texts among those <paramref name="rewrites"/> replace that must outlive the ten-minute rule because
    /// someone reviewed them. Locks the issues it asks about, as a review does, so none can come in before the caller
    /// commits. Ask once per transaction: only one ordered lock can't deadlock with another writer's.
    /// </summary>
    private static async Task<HashSet<(Guid IssueId, int Version)>> ReviewedAsync(
        KuproDbContext db, IEnumerable<(Issue Issue, Guid By)> rewrites, Surface via, DateTimeOffset now, CancellationToken ct)
    {
        var ids = rewrites.Where(r => DescriptionRules.IsDropped(r.Issue, r.By, via, now)).Select(r => r.Issue.Id).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        await db.Database.ExecuteSqlAsync(
            $"SELECT id FROM issues WHERE id = ANY({ids}) AND workspace_id = {db.CurrentWorkspaceId} ORDER BY id FOR NO KEY UPDATE", ct);
        // A review of a version that wasn't kept was checked against the next one that is, which may be today's.
        return [.. (await db.Reviews.Where(r => ids.Contains(r.IssueId))
            .Select(r => new
            {
                r.IssueId,
                Version = db.IssueVersions.Where(v => v.IssueId == r.IssueId && v.Number >= r.Version).Min(v => (int?)v.Number)
                    ?? db.Issues.Where(i => i.Id == r.IssueId).Select(i => i.DescriptionVersion).First(),
            }).Distinct().ToListAsync(ct)).Select(r => (r.IssueId, r.Version))];
    }

    /// <summary>Sets a changed description and its new number, keeping the replaced text unless the rules drop it.</summary>
    /// <param name="reviewed">From <see cref="ReviewedAsync"/>.</param>
    private static void SetDescription(
        KuproDbContext db, Issue issue, string? description, Guid by, Surface via, DateTimeOffset now, HashSet<(Guid IssueId, int Version)> reviewed)
    {
        if (!DescriptionRules.IsDropped(issue, by, via, now) || reviewed.Contains((issue.Id, issue.DescriptionVersion)))
        {
            var replaced = CurrentText.Of(issue).AsVersion();
            replaced.WorkspaceId = issue.WorkspaceId;
            db.IssueVersions.Add(replaced);
        }

        issue.Description = description;
        issue.DescriptionVersion++;
        (issue.DescriptionById, issue.DescriptionVia, issue.DescriptionAt) = (by, via, now);
    }

    /// <summary>
    /// The versions an import brings, for issues still at their first: one that has versions got them from an earlier run,
    /// or someone has edited it since. Numbers a source got wrong leave the issue as it is.
    /// </summary>
    internal async Task AddImportedVersionsAsync(KuproDbContext db, IReadOnlyList<ImportedDescriptions> histories, CancellationToken ct)
    {
        var ids = histories.Select(h => h.IssueId).ToList();
        var issues = await db.Issues.Where(i => ids.Contains(i.Id) && i.DescriptionVersion == 1).ToDictionaryAsync(i => i.Id, ct);
        foreach (var (id, versions) in histories)
        {
            if (!issues.Remove(id, out var issue) || versions.Where(v => v.Current).ToList() is not [var current]
                || versions.Any(v => v.Number < 1 || v.Number > current.Number) || current.Number > MaxImportedVersion || versions.DistinctBy(v => v.Number).Count() != versions.Count)
            {
                continue;
            }

            db.IssueVersions.AddRange(versions.Where(v => !v.Current).Select(v => new IssueVersion
            {
                WorkspaceId = workspace.RequireWorkspaceId(),
                IssueId = id,
                Number = v.Number,
                Body = v.Body,
                WrittenById = v.WrittenById,
                Via = Surface.Import,
                WrittenAt = v.WrittenAt,
            }));
            issue.DescriptionVersion = current.Number;
            (issue.DescriptionById, issue.DescriptionVia, issue.DescriptionAt) = (current.WrittenById, Surface.Import, current.WrittenAt);
        }
    }

    /// <summary>No text is edited this often; it keeps a made-up number from leaving no room to count on from.</summary>
    private const int MaxImportedVersion = 1_000_000;

    private static async Task<IssueResult<CurrentText>> CurrentAsync(KuproDbContext db, string key, CancellationToken ct)
    {
        var asked = await IssueKeys.FindOneAsync(db, key, ct);
        if (asked.Error is { } missing)
        {
            return missing;
        }

        var id = asked.Value!.Id;
        return await db.Issues.AsNoTracking().Where(i => i.Id == id)
            .Select(i => new CurrentText(i.Id, i.Key, i.DescriptionVersion, i.Description, i.DescriptionById, i.DescriptionVia, i.DescriptionAt))
            .SingleOrDefaultAsync(ct) is { } issue ? issue : IssueError.NotFound(key);
    }

    /// <summary>The first version from <paramref name="number"/> on whose text was kept; the current one always is.</summary>
    private static async Task<IssueVersion> KeptAsync(KuproDbContext db, CurrentText issue, int number, CancellationToken ct) =>
        (number == issue.Version ? null : await db.IssueVersions.AsNoTracking()
            .Where(v => v.IssueId == issue.Id && v.Number >= number && v.Number < issue.Version).OrderBy(v => v.Number).FirstOrDefaultAsync(ct))
        ?? issue.AsVersion();

    /// <summary>The text of <paramref name="version"/>, or the next one kept, and the current one, for a review to check its quotes in.</summary>
    internal static async Task<IssueResult<(IssueVersion Asked, IssueVersion Current)>> TextsAsync(KuproDbContext db, string key, int version, CancellationToken ct)
    {
        var current = await CurrentAsync(db, key, ct);
        if ((current.Error ?? OutOfRange(current.Value!, version)) is { } error)
        {
            return error;
        }

        return (await KeptAsync(db, current.Value!, version, ct), current.Value!.AsVersion());
    }

    private static IssueError? OutOfRange(CurrentText issue, int version) =>
        version >= 1 && version <= issue.Version ? null
        : new IssueError("version_not_found", $"{issue.Key} has no version {version}; its description is at version {issue.Version}.");

    private static string Diff(string key, IssueVersion from, IssueVersion to) =>
        TextDiff.Unified(from.Body, to.Body, $"{key} version {from.Number}", $"{key} version {to.Number}");

    /// <summary>An issue's current description with its version.</summary>
    private sealed record CurrentText(Guid Id, string Key, int Version, string? Body, Guid? ById, Surface? Via, DateTimeOffset? At)
    {
        public static CurrentText Of(Issue i) =>
            new(i.Id, i.Key, i.DescriptionVersion, i.Description, i.DescriptionById, i.DescriptionVia, i.DescriptionAt);

        public IssueVersion AsVersion() => new() { IssueId = Id, Number = Version, Body = Body, WrittenById = ById, Via = Via, WrittenAt = At };
    }
}

/// <summary>One issue's description versions from an import.</summary>
internal sealed record ImportedDescriptions(Guid IssueId, IReadOnlyList<ImportedDescription> Versions);

internal sealed record ImportedDescription(int Number, bool Current, string? Body, Guid? WrittenById, DateTimeOffset? WrittenAt);
