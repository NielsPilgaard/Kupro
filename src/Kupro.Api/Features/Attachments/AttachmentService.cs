using Kupro.Api.Data;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Attachments;

/// <summary>
/// Attachments (task 008): create (returns a presigned upload URL), complete (checks the object landed), get (returns
/// a short-lived download URL). Owns Attachment. The tenant filter makes other workspaces' attachments not found.
/// </summary>
public sealed partial class AttachmentService(
    IDbContextFactory<KuproDbContext> dbFactory,
    WorkspaceContext workspace,
    ObjectStorage storage,
    ILogger<AttachmentService> logger,
    TimeProvider clock)
{
    public const long MaxSize = 25 * 1024 * 1024;
    private static readonly TimeSpan UploadWindow = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DownloadWindow = TimeSpan.FromMinutes(5);

    public async Task<IssueResult<AttachmentUpload>> CreateAsync(CreateAttachmentRequest request, CancellationToken ct)
    {
        if (!storage.Enabled)
        {
            return Unavailable;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        Guid? issueId = null;
        if (request.Issue is { } key)
        {
            var normalized = key.Trim().ToUpperInvariant();
            issueId = await db.Issues.Where(i => i.Key == normalized).Select(i => (Guid?)i.Id).SingleOrDefaultAsync(ct);
            if (issueId is null)
            {
                return IssueError.NotFound(normalized);
            }
        }

        var attachment = new Attachment
        {
            Id = Guid.CreateVersion7(),
            WorkspaceId = workspace.RequireWorkspaceId(),
            IssueId = issueId,
            UploadedById = workspace.MemberId,
            FileName = Path.GetFileName(request.FileName.Trim()),
            ContentType = request.ContentType.ToLowerInvariant(),
            Size = request.Size,
            CreatedAt = clock.GetUtcNow(),
        };
        db.Attachments.Add(attachment);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IssueDeletions.IssueIsGone(ex))
        {
            return IssueError.NotFound(request.Issue!);
        }

        var expires = clock.GetUtcNow() + UploadWindow;
        var url = await storage.PresignUploadAsync(ObjectKey(attachment), attachment.ContentType, expires);
        return new AttachmentUpload((await GetAsync(db, attachment.Id, ct))!, url, expires);
    }

    /// <summary>Marks the upload ready once the object exists and is within the size limit.</summary>
    public async Task<IssueResult<AttachmentResponse>> CompleteAsync(Guid id, CancellationToken ct)
    {
        if (!storage.Enabled)
        {
            return Unavailable;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var attachment = await db.Attachments.SingleOrDefaultAsync(a => a.Id == id, ct);
        if (attachment is null)
        {
            return NotFound(id);
        }

        if (attachment.UploadedById != workspace.MemberId)
        {
            return new IssueError("not_uploader", "Only the uploader can complete an upload.");
        }

        if (!attachment.Ready)
        {
            var size = await storage.SizeAsync(ObjectKey(attachment), ct);
            if (size is null)
            {
                return new IssueError("upload_missing", "Nothing was uploaded yet. PUT the file to the upload URL first.");
            }

            if (size > MaxSize)
            {
                await storage.DeleteAsync(ObjectKey(attachment), ct);
                return new IssueError("attachment_too_large", $"Attachments are at most {MaxSize / (1024 * 1024)} MB.");
            }

            attachment.Size = size.Value;
            attachment.Ready = true;
            await db.SaveChangesAsync(ct);
        }

        return await GetAsync(db, id, ct) is { } ready ? await WithDownloadAsync(ready) : NotFound(id);
    }

    public async Task<IssueResult<AttachmentResponse>> GetAsync(Guid id, CancellationToken ct)
    {
        if (!storage.Enabled)
        {
            return Unavailable;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await GetAsync(db, id, ct, SeesOwnerOnly) is { } attachment ? await WithDownloadAsync(attachment) : NotFound(id);
    }

    /// <summary>
    /// Owner-only files (the unmasked feedback screenshot, task 047 D2) are for an Owner signed in to the web app: not
    /// over a token, the CLI or MCP, where an agent's model would read them. Everyone else gets not found.
    /// </summary>
    private bool SeesOwnerOnly => workspace.Role == WorkspaceRole.Owner && workspace.WebSession;

    /// <summary>
    /// Copies an imported file into storage (ADR-019 History: source links die with the subscription). Safe to repeat
    /// for the same ID: a resumed import overwrites what a lost batch uploaded.
    /// </summary>
    internal Task StoreImportedAsync(Guid id, string path, string contentType, CancellationToken ct) =>
        storage.UploadFileAsync($"{workspace.RequireWorkspaceId()}/{id}", path, contentType, ct);

    /// <summary>The stored file of an attachment an undone import made; its row is already gone.</summary>
    internal Task DeleteImportedAsync(Guid id, CancellationToken ct) => storage.DeleteAsync($"{workspace.RequireWorkspaceId()}/{id}", ct);

    /// <summary>
    /// The stored files of deleted attachments, whose rows are already gone. One that fails to delete is logged: it only
    /// costs storage, and the delete it belongs to has committed.
    /// </summary>
    internal async Task DeleteStoredAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        foreach (var id in storage.Enabled ? ids : [])
        {
            try
            {
                await storage.DeleteAsync($"{workspace.RequireWorkspaceId()}/{id}", ct);
            }
#pragma warning disable CA1031 // Whatever storage answers, the rows are gone and the caller's delete stands.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogFileLeft(logger, ex, workspace.RequireWorkspaceId(), id);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Stored file {WorkspaceId}/{AttachmentId} of a deleted attachment could not be deleted")]
    private static partial void LogFileLeft(ILogger logger, Exception exception, Guid workspaceId, Guid attachmentId);

    /// <summary>The row for a file <see cref="StoreImportedAsync"/> stored, with the source's uploader and time; ready at once.</summary>
    internal Attachment AddImported(KuproDbContext db, Guid id, Guid issueId, Guid uploadedById, string fileName, string contentType, long size, DateTimeOffset createdAt)
    {
        var attachment = new Attachment
        {
            Id = id,
            WorkspaceId = workspace.RequireWorkspaceId(),
            IssueId = issueId,
            UploadedById = uploadedById,
            FileName = fileName,
            ContentType = contentType,
            Size = size,
            Ready = true,
            CreatedAt = createdAt,
        };
        db.Attachments.Add(attachment);
        return attachment;
    }

    private async Task<AttachmentResponse> WithDownloadAsync(AttachmentResponse a) =>
        a.Ready
            ? a with
            {
                DownloadUrl = await storage.PresignDownloadAsync(
                    $"{workspace.RequireWorkspaceId()}/{a.Id}", a.FileName, a.ContentType, clock.GetUtcNow() + DownloadWindow),
            }
            : a;

    private static string ObjectKey(Attachment a) => $"{a.WorkspaceId}/{a.Id}";

    private static IssueError Unavailable => new("attachments_unavailable", "File storage is not configured on this server.");

    private static IssueError NotFound(Guid id) => new("attachment_not_found", $"No attachment {id}.");

    private static async Task<AttachmentResponse?> GetAsync(KuproDbContext db, Guid id, CancellationToken ct, bool ownerOnly = false) =>
        await db.Attachments.AsNoTracking().Where(a => a.Id == id && (ownerOnly || !a.OwnerOnly))
            .Select(a => new AttachmentResponse(
                a.Id,
                a.FileName,
                a.ContentType,
                a.Size,
                db.Issues.Where(i => i.Id == a.IssueId).Select(i => i.Key).FirstOrDefault(),
                a.Ready,
                db.Members.Where(m => m.Id == a.UploadedById)
                    .Select(m => new MemberRef(
                        m.Id,
                        m.Kind == MemberKind.Agent
                            ? m.AgentName!
                            : m.DisplayName ?? db.Users.Where(u => u.Id == m.UserId).Select(u => u.DisplayName).FirstOrDefault()!,
                        m.Kind))
                    .First(),
                a.CreatedAt,
                "",
                null))
            .SingleOrDefaultAsync(ct) is { } found
            ? found with { Markdown = MarkdownFor(found) }
            : null;

    private static string MarkdownFor(AttachmentResponse a) =>
        $"{(a.ContentType.StartsWith("image/", StringComparison.Ordinal) ? "!" : "")}"
        + $"[{a.FileName.Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal)}](attachment:{a.Id})";
}
