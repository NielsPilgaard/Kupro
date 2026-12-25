using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using Kupro.Api.Data;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Realtime;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Kupro.Api.Features.Projects;

/// <param name="Key">Issue key prefix: 2-10 uppercase letters/digits starting with a letter, e.g. <c>KUP</c>.</param>
/// <param name="Name">Project name.</param>
/// <param name="Description">Optional Markdown description.</param>
/// <param name="Color">Colour in lists and the delivery plan; picked automatically when omitted.</param>
public sealed record CreateProjectRequest(
    [Required, RegularExpression(ProjectService.KeyPattern)] string Key,
    [Required, StringLength(100, MinimumLength = 1)] string Name,
    [StringLength(2000)] string? Description = null,
    ProjectColor? Color = null);

/// <param name="Key">New key; only allowed while the project has no issues.</param>
/// <param name="Name">New name.</param>
/// <param name="Description">New description.</param>
/// <param name="Color">New colour.</param>
public sealed record UpdateProjectRequest(
    [RegularExpression(ProjectService.KeyPattern)] string? Key = null,
    [StringLength(100, MinimumLength = 1)] string? Name = null,
    [StringLength(2000)] string? Description = null,
    ProjectColor? Color = null);

/// <summary>Hours a project may use, e.g. 11,000 over five years. Optional: most projects have none.</summary>
/// <param name="Hours">Hours in all, above 0.</param>
/// <param name="From">First day of the period; give both dates or neither.</param>
/// <param name="To">Last day of the period.</param>
public sealed record ProjectBudget([Range(0.01, 10_000_000)] decimal Hours, DateOnly? From = null, DateOnly? To = null);

/// <param name="Id">Project id.</param>
/// <param name="Key">Issue key prefix.</param>
/// <param name="Name">Project name.</param>
/// <param name="Description">Markdown description.</param>
/// <param name="Color">Display colour.</param>
/// <param name="IssueCount">Issues created so far (including deleted ones; it is the key counter).</param>
/// <param name="CreatedAt">Creation time.</param>
/// <param name="Budget">Hour budget; null when the project has none. What it has used is in the plan.</param>
public sealed record ProjectResponse(
    Guid Id, string Key, string Name, string? Description, ProjectColor Color, int IssueCount, DateTimeOffset CreatedAt,
    ProjectBudget? Budget);

public enum ProjectChangeResult
{
    Ok,
    NotFound,
    KeyTaken,
    KeyLocked,
}

/// <summary>Projects in the current workspace. Owns the Project entity.</summary>
public sealed class ProjectService(
    IDbContextFactory<KuproDbContext> dbFactory, WorkspaceContext workspace, WorkspaceCache cache, RealtimeEvents realtime,
    TimeProvider clock)
{
    public const string KeyPattern = "^[A-Z][A-Z0-9]{1,9}$";

    private static readonly Expression<Func<Project, ProjectResponse>> ToResponse =
        p => new ProjectResponse(p.Id, p.Key, p.Name, p.Description, p.Color, p.IssueCounter, p.CreatedAt,
            p.BudgetHours == null ? null : new ProjectBudget(p.BudgetHours.Value, p.BudgetFrom, p.BudgetTo));

    private static readonly Func<Project, ProjectResponse> ToResponseFn = ToResponse.Compile();

    public async Task<IReadOnlyList<ProjectResponse>> ListAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Projects.AsNoTracking().OrderBy(p => p.Name).Select(ToResponse).ToListAsync(ct);
    }

    public async Task<ProjectResponse?> GetAsync(string key, CancellationToken ct)
    {
        var normalized = key.ToUpperInvariant();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Projects.AsNoTracking().Where(p => p.Key == normalized).Select(ToResponse)
            .SingleOrDefaultAsync(ct);
    }

    public async Task<(ProjectChangeResult Result, ProjectResponse? Project)> CreateAsync(
        CreateProjectRequest request, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await db.Projects.AnyAsync(p => p.Key == request.Key, ct))
        {
            return (ProjectChangeResult.KeyTaken, null);
        }

        var count = await db.Projects.CountAsync(ct);
        var project = new Project
        {
            Id = Guid.CreateVersion7(),
            WorkspaceId = workspace.RequireWorkspaceId(),
            Key = request.Key,
            Name = request.Name.Trim(),
            Description = request.Description,
            Color = request.Color ?? (ProjectColor)(count % Enum.GetValues<ProjectColor>().Length),
            IssueCounter = await LastDeletedNumberAsync(db, request.Key, ct),
            CreatedAt = clock.GetUtcNow(),
        };
        db.Projects.Add(project);

        return await TrySaveAsync(db, ct)
            ? (ProjectChangeResult.Ok, ToResponseFn(project))
            : (ProjectChangeResult.KeyTaken, null);
    }

    public async Task<(ProjectChangeResult Result, ProjectResponse? Project)> UpdateAsync(
        string key, UpdateProjectRequest request, CancellationToken ct)
    {
        var normalized = key.ToUpperInvariant();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var project = await db.Projects.SingleOrDefaultAsync(p => p.Key == normalized, ct);
        if (project is null)
        {
            return (ProjectChangeResult.NotFound, null);
        }

        if (request.Key is { } newKey && newKey != project.Key)
        {
            // Issue keys (KUP-12) are permanent references in commits, docs and agent memory.
            if (project.IssueCounter > 0)
            {
                return (ProjectChangeResult.KeyLocked, null);
            }

            project.Key = newKey;
            project.IssueCounter = await LastDeletedNumberAsync(db, newKey, ct);
        }

        project.Name = request.Name?.Trim() ?? project.Name;
        project.Description = request.Description ?? project.Description;
        project.Color = request.Color ?? project.Color;

        return await TrySaveAsync(db, ct)
            ? (ProjectChangeResult.Ok, ToResponseFn(project))
            : (ProjectChangeResult.KeyTaken, null);
    }

    /// <summary>Why a budget can't be saved, or null. Covers the hours too: MCP calls don't go through model validation.</summary>
    public static IssueError? BudgetError(ProjectBudget budget)
    {
        if (budget.Hours is < 0.01m or > 10_000_000m)
        {
            return new IssueError("invalid_budget", "hours must be above 0 and at most 10,000,000.");
        }

        return budget.From is null != budget.To is null || budget.To < budget.From
            ? new IssueError("invalid_budget", "Give both from and to, with to on or after from, or neither.")
            : null;
    }

    /// <summary>Sets a project's hour budget, replacing the one it had.</summary>
    public async Task<IssueResult<ProjectBudget>> SetBudgetAsync(string key, ProjectBudget budget, CancellationToken ct)
    {
        if (BudgetError(budget) is { } error)
        {
            return error;
        }

        var saved = budget with { Hours = Math.Round(budget.Hours, 2, MidpointRounding.AwayFromZero) };
        return await SaveBudgetAsync(key, saved, ct) ? saved : new IssueError("project_not_found", $"No project {key}.");
    }

    /// <summary>Removes a project's budget. False when there is no such project.</summary>
    public Task<bool> ClearBudgetAsync(string key, CancellationToken ct) => SaveBudgetAsync(key, null, ct);

    private async Task<bool> SaveBudgetAsync(string key, ProjectBudget? budget, CancellationToken ct)
    {
        var normalized = key.ToUpperInvariant();
        var (hours, from, to) = (budget?.Hours, budget?.From, budget?.To);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // Not a tracked save: IssueCounter is a concurrency token, and an issue created meanwhile is no conflict here.
        var found = await db.Projects.Where(p => p.Key == normalized).ExecuteUpdateAsync(
            s => s.SetProperty(p => p.BudgetHours, hours).SetProperty(p => p.BudgetFrom, from).SetProperty(p => p.BudgetTo, to), ct) > 0;
        if (found)
        {
            await realtime.ChangedAsync(ChangeTopic.Plan);
        }

        return found;
    }

    /// <summary>
    /// Reserves <paramref name="count"/> issue numbers atomically and returns the last one. Called by IssueService;
    /// a failed insert afterwards leaves a gap, which is fine for keys.
    /// </summary>
    public static async Task<int> AllocateIssueNumbersAsync(
        KuproDbContext db, Guid projectId, int count, CancellationToken ct)
    {
        var last = await db.Database.SqlQuery<int>($"""
            UPDATE projects SET issue_counter = issue_counter + {count}
            WHERE id = {projectId} AND workspace_id = {db.CurrentWorkspaceId}
            RETURNING issue_counter AS "Value"
            """).ToListAsync(ct);
        return last.Single();
    }

    /// <summary>
    /// Where a project's numbers start: undoing an import removes the project but not the keys of issues deleted in it,
    /// and those never lead to another issue (task 060).
    /// </summary>
    private static async Task<int> LastDeletedNumberAsync(KuproDbContext db, string key, CancellationToken ct) =>
        (await IssueDeletions.DeletedNumbersAsync(db, key, ct)).DefaultIfEmpty(0).Max();

    /// <summary>A project an import creates, in the caller's context so it commits with what the import recorded about it.</summary>
    internal async Task<Project> AddImportedAsync(KuproDbContext db, string key, string name, int existingProjects, CancellationToken ct)
    {
        var project = new Project
        {
            Id = Guid.CreateVersion7(),
            WorkspaceId = workspace.RequireWorkspaceId(),
            Key = key,
            Name = name,
            Color = (ProjectColor)(existingProjects % Enum.GetValues<ProjectColor>().Length),
            IssueCounter = await LastDeletedNumberAsync(db, key, ct),
            CreatedAt = clock.GetUtcNow(),
        };
        db.Projects.Add(project);
        return project;
    }

    /// <summary>
    /// Moves the counter past the highest number an import keeps (ADR-019 Keys). Locks the project row until the caller
    /// commits: creates already under way finish first, and later ones get a number above the kept ones.
    /// </summary>
    internal static Task ReserveImportedNumbersAsync(KuproDbContext db, Guid projectId, int highest, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            UPDATE projects SET issue_counter = GREATEST(issue_counter, {highest})
            WHERE id = {projectId} AND workspace_id = {db.CurrentWorkspaceId}
            """, ct);

    private async Task<bool> TrySaveAsync(KuproDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            // No realtime event for project writes, so nothing else invalidates: the plan lists projects with name, colour and key.
            cache.Invalidate();
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return false;
        }
        catch (DbUpdateConcurrencyException)
        {
            // IssueCounter is a concurrency token: an issue was created while the key was being changed.
            return false;
        }
    }
}
