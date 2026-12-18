using System.Globalization;
using System.Security.Cryptography;
using Kupro.Api.Data;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Feedback;

/// <summary>
/// Feedback keys (task 047 §4): Owners create, change and revoke the publishable keys a site's widget sends with.
/// Owns FeedbackKey. Reports are filed by the workspace's <c>feedback</c> agent member, created with the first key.
/// </summary>
public sealed class FeedbackKeyService(
    IDbContextFactory<KuproDbContext> dbFactory,
    WorkspaceContext workspace,
    WorkspaceService workspaces,
    TimeProvider clock)
{
    public const string AgentName = "feedback";
    public const int MaxOrigins = 20;
    public const string AccentPattern = "^#[0-9a-fA-F]{6}$";

    private const string KeyAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

    public async Task<IReadOnlyList<FeedbackKeyResponse>> ListAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await Responses(db, db.FeedbackKeys.OrderBy(k => k.RevokedAt != null).ThenByDescending(k => k.CreatedAt)).ToListAsync(ct);
    }

    public async Task<IssueResult<FeedbackKeyResponse>> CreateAsync(CreateFeedbackKeyRequest request, CancellationToken ct)
    {
        var origins = Origins(request.Origins);
        if (origins.Error is { } invalid)
        {
            return invalid;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var project = request.Project.Trim().ToUpperInvariant();
        var projectId = await db.Projects.Where(p => p.Key == project).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        if (projectId is null)
        {
            return new IssueError("project_not_found", $"No project {project}.");
        }

        if (await AgentIdAsync(db, ct) is not { } agentId)
        {
            return new IssueError("feedback_agent_unavailable",
                $"The {AgentName} agent member can't file reports here: it is deactivated, or acts for someone who is no longer an Owner.");
        }

        var key = new FeedbackKey
        {
            Id = Guid.CreateVersion7(),
            WorkspaceId = workspace.RequireWorkspaceId(),
            ProjectId = projectId.Value,
            AgentId = agentId,
            Name = request.Name.Trim(),
            Key = FeedbackKey.Prefix + RandomNumberGenerator.GetString(KeyAlphabet, 24),
            Origins = origins.Value!,
            Trigger = request.Trigger,
            Position = request.Position,
            ButtonText = Text(request.ButtonText),
            Accent = Text(request.Accent)?.ToLowerInvariant(),
            CreatedById = workspace.MemberId,
            CreatedAt = clock.GetUtcNow(),
        };
        db.FeedbackKeys.Add(key);
        await db.SaveChangesAsync(ct);
        return await Responses(db, db.FeedbackKeys.Where(k => k.Id == key.Id)).SingleAsync(ct);
    }

    public async Task<IssueResult<FeedbackKeyResponse>> UpdateAsync(Guid id, UpdateFeedbackKeyRequest request, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var key = await db.FeedbackKeys.SingleOrDefaultAsync(k => k.Id == id, ct);
        if (key is null)
        {
            return NotFound(id);
        }

        if (key.RevokedAt is not null)
        {
            return new IssueError("feedback_key_revoked", "This key is revoked. Create a new one.");
        }

        if (request.Origins is { } requested)
        {
            var origins = Origins(requested);
            if (origins.Error is { } invalid)
            {
                return invalid;
            }

            key.Origins = origins.Value!;
        }

        key.Name = request.Name?.Trim() ?? key.Name;
        key.Trigger = request.Trigger ?? key.Trigger;
        key.Position = request.Position ?? key.Position;
        key.ButtonText = request.ButtonText is null ? key.ButtonText : Text(request.ButtonText);
        key.Accent = request.Accent is null ? key.Accent : Text(request.Accent)?.ToLowerInvariant();
        await db.SaveChangesAsync(ct);
        return await Responses(db, db.FeedbackKeys.Where(k => k.Id == id)).SingleAsync(ct);
    }

    /// <summary>Stops the key taking reports, at once. Reports it filed stay. Revoking twice is fine.</summary>
    public async Task<IssueError?> RevokeAsync(Guid id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var key = await db.FeedbackKeys.SingleOrDefaultAsync(k => k.Id == id, ct);
        if (key is null)
        {
            return NotFound(id);
        }

        key.RevokedAt ??= clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>
    /// <c>https://host[:port]</c>, lower-cased, without path or default port. A bare host means https; plain http only
    /// for localhost, so a key can't be sent over an unencrypted page.
    /// </summary>
    public static string? NormalizeOrigin(string? value)
    {
        var text = value?.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.AbsolutePath != "/" || uri.Query.Length > 0
            || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0 || uri.HostNameType == UriHostNameType.Unknown
            // A site has a dot in its name; the Origin "null" (a sandboxed frame, a file) doesn't.
            || (!uri.IsLoopback && !uri.IdnHost.Contains('.', StringComparison.Ordinal)))
        {
            return null;
        }

        // Browsers send a Danish domain (blåbær.dk) in punycode, so both sides are compared that way.
        return uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)
            ? $"{uri.Scheme}://{uri.IdnHost.ToLowerInvariant()}{(uri.IsDefaultPort ? "" : string.Create(CultureInfo.InvariantCulture, $":{uri.Port}"))}"
            : null;
    }

    private static IssueResult<List<string>> Origins(IReadOnlyList<string> values)
    {
        var origins = new List<string>();
        foreach (var value in values)
        {
            if (NormalizeOrigin(value) is not { } origin)
            {
                return new IssueError("origin_invalid",
                    $"\"{value}\" isn't a site: give a host (example.com) or an origin (https://app.example.com; http only for localhost).");
            }

            if (!origins.Contains(origin))
            {
                origins.Add(origin);
            }
        }

        return origins;
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IssueError NotFound(Guid id) => new("feedback_key_not_found", $"No feedback key {id}.");

    /// <summary>
    /// The <c>feedback</c> agent member: reused if it exists and acts for an Owner, otherwise created for the Owner
    /// making the first key. Token creation refuses the name, so no Member can hold the widget's identity.
    /// </summary>
    private async Task<Guid?> AgentIdAsync(KuproDbContext db, CancellationToken ct)
    {
        IQueryable<Member> Agent() => db.Members.Where(m => m.Kind == MemberKind.Agent && m.AgentName == AgentName);
        var existing = await Agent()
            .Select(m => new
            {
                m.Id,
                m.Status,
                ForOwner = db.Members.Any(o => o.Kind == MemberKind.Human && o.UserId == m.UserId
                    && o.Role == WorkspaceRole.Owner && o.Status == MemberStatus.Active),
            })
            .SingleOrDefaultAsync(ct);
        if (existing is not null)
        {
            return existing is { Status: MemberStatus.Active, ForOwner: true } ? existing.Id : null;
        }

        await workspaces.EnsureAgentMemberAsync(workspace.Slug, workspace.UserId, AgentName, capped: false, ct);
        return await Agent().Select(m => (Guid?)m.Id).SingleOrDefaultAsync(ct);
    }

    private static IQueryable<FeedbackKeyResponse> Responses(KuproDbContext db, IQueryable<FeedbackKey> keys) =>
        keys.AsNoTracking().Select(k => new FeedbackKeyResponse(
            k.Id,
            k.Name,
            k.Key,
            db.Projects.Where(p => p.Id == k.ProjectId).Select(p => p.Key).First(),
            k.Origins,
            new FeedbackAppearance(k.Trigger, k.Position, k.ButtonText, k.Accent),
            k.CreatedAt,
            k.LastUsedAt,
            k.RevokedAt));
}
