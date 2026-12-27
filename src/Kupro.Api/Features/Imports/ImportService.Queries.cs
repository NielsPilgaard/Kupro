using System.Text.Json;
using System.Text.RegularExpressions;
using Kupro.Api.Data;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Workspaces;
using Kupro.Import.Snapshot;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Imports;

/// <summary>An import as the owner sees it. The token itself is never returned; <see cref="HasToken"/> says whether one is kept.</summary>
/// <param name="Committed">A commit has succeeded at least once: setup is done.</param>
/// <param name="RecentCommits">The last commits, oldest first, for the list's sparkline without a request per import.</param>
/// <param name="Deletable">Nothing it created is still here, so it can be deleted. Otherwise it can be undone first.</param>
/// <param name="People">Everyone the import brought in and how; only on <c>getImport</c>, null on the list.</param>
public sealed record ImportResponse(
    Guid Id,
    string SourceKind,
    string? BaseUrl,
    ImportState State,
    bool AutoSync,
    bool HasToken,
    DateTimeOffset? TokenRejectedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastRunAt,
    DateTimeOffset? LastChangeAt,
    DateTimeOffset? FinishedAt,
    ImportRunResponse? LastRun,
    bool Committed,
    IReadOnlyList<ImportRunResponse> RecentCommits,
    bool Deletable,
    IReadOnlyList<ImportPersonResponse>? People = null);

/// <summary>How a source person came in: matched to a member, invited, or still a placeholder.</summary>
public enum ImportPersonOutcome
{
    Matched,
    Invited,
    Placeholder,
}

/// <summary>A source person the import brought in, as the member they are now (task 061 Q1).</summary>
public sealed record ImportPersonResponse(string SourceId, Guid MemberId, ImportPersonOutcome Outcome);

/// <summary>A dry run or a commit. <see cref="Counts"/> is what a commit did so far; a finished one's report is on <c>getImportRun</c>.</summary>
public sealed record ImportRunResponse(
    Guid Id, ImportRunKind Kind, ImportRunState State, ImportRunCounts? Counts, string? Error, DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt);

/// <summary>A run with what it found: the plan of a dry run, or a commit's report.</summary>
public sealed record ImportRunDetail(ImportRunResponse Run, ImportPlan? Plan, ImportRunReport? Report);

/// <summary>The mapping in force, or the one Kupro proposes when none is saved yet.</summary>
public sealed record ImportMappingResponse(ImportMapping Mapping, bool Saved);

/// <summary>
/// A field both sides changed. <see cref="Kupro"/> and <see cref="Source"/> are for reading (names, keys, dates); the
/// raw values are Kupro's own (member and sprint ids, enum names).
/// </summary>
public sealed record ImportConflictResponse(
    Guid Id, string IssueKey, string IssueTitle, string Field, string? Kupro, string? Source, JsonElement? KuproValue, JsonElement? SourceValue,
    ImportConflictState State, DateTimeOffset UpdatedAt);

/// <param name="UseSource">True applies the source's value; false keeps Kupro's.</param>
public sealed record ResolveConflictRequest(bool UseSource);

/// <param name="Enabled">Run hourly until Finish; off after 30 days with no change on either side.</param>
public sealed record AutoSyncRequest(bool Enabled);

/// <param name="Token">The new source token. Stored encrypted and never returned.</param>
public sealed record ImportTokenRequest([System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.MaxLength(4096)] string Token)
{
    /// <summary>Without the token: MVC logs action arguments this way at trace level.</summary>
    public override string ToString() => nameof(ImportTokenRequest);
}

/// <summary>What an uploaded file holds: a snapshot's or an export's description, or a CSV's columns.</summary>
public sealed record ImportUpload(SourceDescription? Description, CsvPreview? Csv);

/// <summary>Reads for the import surfaces (REST, CLI and the read-only MCP tool).</summary>
public sealed partial class ImportService
{
    private const int MaxRuns = 50;
    private const int MaxConflicts = 200;
    private const int MaxShown = 200;
    private const int RecentCommits = 14;

    public async Task<IReadOnlyList<ImportResponse>> ListAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var imports = await db.WorkspaceImports.AsNoTracking().OrderByDescending(i => i.CreatedAt).ToListAsync(ct);
        return await ResponsesAsync(db, imports, ct);
    }

    /// <summary>Each import with its last run, whether it committed or can be deleted, and its recent commits: four queries for any number of imports.</summary>
    private static async Task<IReadOnlyList<ImportResponse>> ResponsesAsync(KuproDbContext db, IReadOnlyList<WorkspaceImport> imports, CancellationToken ct)
    {
        var ids = imports.Select(i => i.Id).ToList();
        var runs = db.ImportRuns.AsNoTracking().Where(r => ids.Contains(r.ImportId));
        var last = (await runs.GroupBy(r => r.ImportId).Select(g => g.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).First()).ToListAsync(ct))
            .ToDictionary(r => r.ImportId);
        // Per import, its newest commits: a lateral join, so auto-sync's hourly runs aren't all loaded to keep fourteen.
        var recent = (await db.WorkspaceImports.AsNoTracking().Where(i => ids.Contains(i.Id))
                .SelectMany(i => db.ImportRuns.Where(r => r.ImportId == i.Id && r.Kind == ImportRunKind.Commit)
                    .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Take(RecentCommits))
                .AsNoTracking().ToListAsync(ct))
            .ToLookup(r => r.ImportId);
        var committed = (await runs.Where(r => r.Kind == ImportRunKind.Commit && r.State == ImportRunState.Succeeded).Select(r => r.ImportId).Distinct().ToListAsync(ct))
            .ToHashSet();
        var kept = (await Kept(db).Where(i => ids.Contains(i.Id)).Select(i => i.Id).ToListAsync(ct)).ToHashSet();
        return [.. imports.Select(i => Response(i, last.GetValueOrDefault(i.Id), committed.Contains(i.Id), [.. recent[i.Id].OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).Select(RunResponse)], !kept.Contains(i.Id)))];
    }

    public async Task<IssueResult<ImportResponse>> GetAsync(Guid importId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var import = await db.WorkspaceImports.AsNoTracking().SingleOrDefaultAsync(i => i.Id == importId, ct);
        if (import is null)
        {
            return NotFound(importId);
        }

        var created = await db.ImportedItems.AsNoTracking()
            .Where(i => i.ImportId == importId && i.SourceKind == ImportedKinds.Person && i.EntityKind == ImportedEntityKind.Member)
            .Join(db.Members, i => i.EntityId, m => m.Id, (i, m) => new ImportedPerson(i.SourceId, m.Id, m.Status, m.JoinedAt > i.CreatedAt))
            .ToListAsync(ct);
        var response = (await ResponsesAsync(db, [import], ct))[0];
        var mapping = import.Mapping is { } json ? ImportMapping.FromJson(json) : null;
        return response with { People = PeopleOf(mapping, created, response.Committed) };
    }

    /// <summary>
    /// A person row the import made: a placeholder, maybe invited since, or merged into a member. <paramref name="JoinedSince"/>:
    /// the member joined after the row was made, so the import's placeholder accepted an invite; a merge target had joined before.
    /// </summary>
    internal sealed record ImportedPerson(string SourceId, Guid MemberId, MemberStatus Status, bool JoinedSince = false);

    /// <summary>
    /// Who the import brought in. Rows it made show as they are now: a placeholder, invited (also once they joined, if
    /// the mapping invited them), or matched when merged into a member, also after an invite that failed. Members don't
    /// record which import matched them, so matches come from the saved mapping, once a commit has run.
    /// </summary>
    internal static IReadOnlyList<ImportPersonResponse> PeopleOf(ImportMapping? mapping, IReadOnlyList<ImportedPerson> created, bool committed)
    {
        var people = new List<ImportPersonResponse>();
        foreach (var p in created)
        {
            var invite = mapping?.People.GetValueOrDefault(p.SourceId)?.Action == PersonAction.Invite;
            var outcome = p.Status switch
            {
                MemberStatus.Placeholder => ImportPersonOutcome.Placeholder,
                MemberStatus.Invited => ImportPersonOutcome.Invited,
                _ => invite && p.JoinedSince ? ImportPersonOutcome.Invited : ImportPersonOutcome.Matched,
            };
            people.Add(new ImportPersonResponse(p.SourceId, p.MemberId, outcome));
        }

        if (committed && mapping is not null)
        {
            var made = created.Select(p => p.SourceId).ToHashSet(StringComparer.Ordinal);
            people.AddRange(mapping.People
                .Where(p => p.Value is { Action: PersonAction.Member, MemberId: not null } && !made.Contains(p.Key))
                .Select(p => new ImportPersonResponse(p.Key, p.Value.MemberId!.Value, ImportPersonOutcome.Matched)));
        }

        return [.. people.OrderBy(p => p.Outcome).ThenBy(p => p.SourceId, StringComparer.Ordinal)];
    }

    public async Task<IssueResult<IReadOnlyList<ImportRunResponse>>> ListRunsAsync(Guid importId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (!await db.WorkspaceImports.AnyAsync(i => i.Id == importId, ct))
        {
            return NotFound(importId);
        }

        var runs = await db.ImportRuns.AsNoTracking().Where(r => r.ImportId == importId).OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Take(MaxRuns).ToListAsync(ct);
        return runs.Select(RunResponse).ToList();
    }

    /// <summary>A run by its id; with <paramref name="importId"/>, only if it belongs to that import.</summary>
    public async Task<IssueResult<ImportRunDetail>> GetRunAsync(Guid? importId, Guid runId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var run = await db.ImportRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId && (importId == null || r.ImportId == importId), ct);
        if (run is null)
        {
            return new IssueError("run_not_found", $"No import run {runId}.");
        }

        var web = JsonSerializerOptions.Web;
        return new ImportRunDetail(
            RunResponse(run),
            run.Kind == ImportRunKind.DryRun && run.Report is { } plan ? JsonSerializer.Deserialize<ImportPlan>(plan, web) : null,
            run.Kind == ImportRunKind.Commit && run.Report is { } report ? JsonSerializer.Deserialize<ImportRunReport>(report, web) : null);
    }

    public async Task<IssueResult<ImportMappingResponse>> GetMappingAsync(Guid importId, CancellationToken ct, bool propose = false)
    {
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var saved = await db.WorkspaceImports.AsNoTracking().Where(i => i.Id == importId).Select(i => new { i.Mapping }).SingleOrDefaultAsync(ct);
            if (saved is null)
            {
                return NotFound(importId);
            }

            if (saved.Mapping is { } json && !propose)
            {
                return new ImportMappingResponse(ImportMapping.FromJson(json), Saved: true);
            }
        }

        var proposed = await ProposeMappingAsync(importId, ct);
        return proposed.Error is { } error ? error : new ImportMappingResponse(proposed.Value!, Saved: false);
    }

    /// <summary>Saves the owner's choices. Applies from the next run; what earlier runs imported keeps its shape.</summary>
    public async Task<IssueResult<ImportMapping>> SetMappingAsync(Guid importId, ImportMapping mapping, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var import = await db.WorkspaceImports.SingleOrDefaultAsync(i => i.Id == importId, ct);
        if (Unusable(import, importId) is { } error)
        {
            return error;
        }

        if (mapping.Projects.Values.Concat(mapping.EpicProjects.Values).FirstOrDefault(p => !ProjectKeyPattern().IsMatch(p.Key)) is { } badKey)
        {
            return new IssueError("invalid_mapping", $"{badKey.Key} isn't a valid project key: 2 to 10 letters or digits, starting with a letter.");
        }

        if (mapping.Scope.SkipEpics.FirstOrDefault(mapping.EpicProjects.ContainsKey) is { } both)
        {
            return new IssueError("invalid_mapping", $"{both} is both a project of its own and left out. Pick one.");
        }

        var own = mapping.Projects.Where(p => mapping.Scope.Projects.Count == 0 || mapping.Scope.Projects.Contains(p.Key)).Select(p => p.Value.Key);
        if (own.Intersect(mapping.EpicProjects.Values.Select(p => p.Key), StringComparer.Ordinal).FirstOrDefault() is { } shared)
        {
            return new IssueError("invalid_mapping", $"{shared} is the key of a source project and of an Epic's project. Give one of them another key.");
        }

        if (mapping.HoursPerPoint is < 0 or > 1000)
        {
            return new IssueError("invalid_mapping", "Hours per point is between 0 and 1000.");
        }

        var memberIds = mapping.People.Values.Where(p => p.Action == PersonAction.Member).Select(p => p.MemberId).ToList();
        if (memberIds.Any(id => id is null))
        {
            return new IssueError("invalid_mapping", "A person mapped to a member needs the member's id.");
        }

        var ids = memberIds.OfType<Guid>().Distinct().ToList();
        var found = await db.Members.CountAsync(m => ids.Contains(m.Id) && m.Kind == MemberKind.Human
            && (m.Status == MemberStatus.Active || m.Status == MemberStatus.Placeholder), ct);
        if (found != ids.Count)
        {
            return new IssueError("invalid_mapping", "A person is mapped to someone who isn't an active member or placeholder of this workspace.");
        }

        // A type turned back on brings its items from before the cursor too: the next run reads the whole source (task 061 B2).
        if (import!.Cursor is not null && import.Mapping is { } saved
            && ImportMapping.FromJson(saved).Scope.SkipTypes.Except(mapping.Scope.SkipTypes, StringComparer.Ordinal).Any())
        {
            import.Cursor = null;
            import.SourceReadAt = null;
        }

        import.Mapping = mapping.ToJson();
        await db.SaveChangesAsync(ct);
        return mapping;
    }

    /// <summary>Open conflicts by default, oldest first; <paramref name="after"/> continues from the last one seen.</summary>
    public async Task<IssueResult<IReadOnlyList<ImportConflictResponse>>> ListConflictsAsync(Guid importId, bool all, Guid? after, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (!await db.WorkspaceImports.AnyAsync(i => i.Id == importId, ct))
        {
            return NotFound(importId);
        }

        var rows = await db.ImportConflicts.AsNoTracking()
            .Where(c => c.ImportId == importId && (all || c.State == ImportConflictState.Open) && (after == null || c.Id.CompareTo(after.Value) > 0))
            .OrderBy(c => c.Id).Take(MaxConflicts)
            .Join(db.Issues, c => c.IssueId, i => i.Id, (c, i) => new { Conflict = c, i.Key, i.Title })
            .ToListAsync(ct);

        var values = rows.SelectMany(r => new[] { (r.Conflict.Field, r.Conflict.KuproValue), (r.Conflict.Field, r.Conflict.SourceValue) })
            .Select(v => (v.Field, Value: Parse(v.Item2))).ToList();
        Guid[] IdsOf(string field) => [.. values.Where(v => v.Field == field && v.Value?.ValueKind == JsonValueKind.String)
            .Select(v => Guid.TryParse(v.Value!.Value.GetString(), out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct()];
        var (memberIds, parentIds, sprintIds) = (IdsOf(ImportedField.Assignee), IdsOf(ImportedField.Parent), IdsOf(ImportedField.Sprint));
        var members = await db.Members.AsNoTracking().Where(m => memberIds.Contains(m.Id))
            .Select(m => new { m.Id, Name = m.DisplayName ?? db.Users.Where(u => u.Id == m.UserId).Select(u => u.DisplayName).FirstOrDefault() ?? m.AgentName })
            .ToDictionaryAsync(m => m.Id, m => m.Name, ct);
        var parents = await db.Issues.AsNoTracking().Where(i => parentIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.Key, ct);
        var sprints = await db.Sprints.AsNoTracking().Where(s => sprintIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);

        string? Show(string field, JsonElement? value) => value switch
        {
            null or { ValueKind: JsonValueKind.Null } => null,
            { ValueKind: JsonValueKind.Array } list => string.Join(", ", list.EnumerateArray().Select(v => v.ToString())),
            { ValueKind: JsonValueKind.String } text when Guid.TryParse(text.GetString(), out var id) => field switch
            {
                ImportedField.Assignee => members.GetValueOrDefault(id),
                ImportedField.Parent => parents.GetValueOrDefault(id),
                ImportedField.Sprint => sprints.GetValueOrDefault(id),
                _ => text.GetString(),
            },
            { ValueKind: JsonValueKind.String } text when field == ImportedField.Description => Short(text.GetString()!),
            { } other => other.ToString(),
        };

        return rows.Select(r =>
        {
            var (kupro, source) = (Parse(r.Conflict.KuproValue), Parse(r.Conflict.SourceValue));
            return new ImportConflictResponse(r.Conflict.Id, r.Key, r.Title, r.Conflict.Field, Show(r.Conflict.Field, kupro), Show(r.Conflict.Field, source),
                kupro, source, r.Conflict.State, r.Conflict.UpdatedAt);
        }).ToList();
    }

    /// <summary>Takes the file the import reads: a snapshot, a CSV or a Kupro export, as its source kind says.</summary>
    public async Task<IssueResult<ImportUpload>> UploadAsync(Guid importId, string path, CancellationToken ct)
    {
        string? kind;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            kind = await db.WorkspaceImports.Where(i => i.Id == importId).Select(i => i.SourceKind).SingleOrDefaultAsync(ct);

            // A run in progress reads the file it started with, and a finished or undone import keeps no customer data.
            if (kind is not null && await ClosedAsync(db, importId, ct) is { } closed)
            {
                return closed;
            }
        }

        switch (kind)
        {
            case null:
                return NotFound(importId);
            case SourceKinds.Csv:
                var csv = await StoreCsvAsync(importId, path, ct);
                return csv.Error is { } csvError ? csvError : new ImportUpload(null, csv.Value);
            case SourceKinds.Kupro:
                var export = await StoreExportAsync(importId, path, ct);
                return export.Error is { } exportError ? exportError : new ImportUpload(export.Value, null);
            default:
                var snapshot = await StoreSnapshotAsync(importId, path, ct);
                return snapshot.Error is { } snapshotError ? snapshotError : new ImportUpload(Described(snapshot.Value!), null);
        }
    }

    private static ImportResponse Response(WorkspaceImport i, ImportRun? last, bool committed, IReadOnlyList<ImportRunResponse> recent, bool deletable) =>
        new(i.Id, i.SourceKind, i.BaseUrl, i.State, i.AutoSync, i.EncryptedToken is not null, i.TokenRejectedAt, i.CreatedAt, i.LastRunAt, i.LastChangeAt, i.FinishedAt,
            last is null ? null : RunResponse(last), committed, recent, deletable);

    private static ImportRunResponse RunResponse(ImportRun r) =>
        new(r.Id, r.Kind, r.State, r.Counts is { } json ? JsonSerializer.Deserialize<ImportRunCounts>(json, JsonSerializerOptions.Web) : null, r.Error,
            r.CreatedAt, r.StartedAt, r.CompletedAt);

    private static IssueError NotFound(Guid importId) => new("import_not_found", $"No import {importId}.");

    private static JsonElement? Parse(string? json) => json is null ? null : JsonElement.Parse(json);

    private static string Short(string text) => text.Length <= MaxShown ? text : string.Concat(text.AsSpan(0, MaxShown), "…");

    [GeneratedRegex(ProjectService.KeyPattern)]
    private static partial Regex ProjectKeyPattern();
}
