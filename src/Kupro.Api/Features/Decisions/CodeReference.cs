using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.RegularExpressions;
using Kupro.Api.Features.Issues;

namespace Kupro.Api.Features.Decisions;

/// <summary>
/// Code as the writer saw it: a commit, not a branch, so it always shows the same lines. Kupro keeps the reference and
/// never the code (task 091 D5).
/// </summary>
/// <param name="Repo">The remote's URL, from <c>git remote get-url origin</c>; SSH forms work. Kept as https, without credentials.</param>
/// <param name="Commit">Full commit hash. Use a pushed commit, or the link leads nowhere.</param>
/// <param name="Path">File path from the repository's root.</param>
/// <param name="Lines">A line or a range: <c>10</c> or <c>10-20</c>. Leave out for the whole file.</param>
public sealed record CodeReference(
    [Required, StringLength(CodeReferences.MaxLength)] string Repo,
    [Required, StringLength(64)] string Commit,
    [Required, StringLength(CodeReferences.MaxLength)] string Path,
    [StringLength(24)] string? Lines = null);

/// <param name="Url">Link to the lines at that commit on GitHub or GitLab; null for other hosts.</param>
public sealed record CodeReferenceResponse(string Repo, string Commit, string Path, string? Lines, string? Url);

/// <summary>Reads and links code references, without a database or a network.</summary>
public static partial class CodeReferences
{
    public const int MaxLength = 500;

    /// <summary>The reference in the one form that is stored, or what is wrong with it.</summary>
    public static IssueResult<CodeReference> Normalize(CodeReference? reference)
    {
        if (reference is null || Repo(reference.Repo) is not { } repo)
        {
            return Invalid("repo must be the remote's URL, such as https://github.com/acme/app or git@github.com:acme/app.git.");
        }

        var commit = reference.Commit?.Trim().ToLowerInvariant() ?? "";
        if (!FullHash().IsMatch(commit))
        {
            return Invalid("commit must be the full hash, from git rev-parse HEAD.");
        }

        var path = (reference.Path ?? "").Trim().Replace('\\', '/');
        path = path.StartsWith("./", StringComparison.Ordinal) ? path[2..] : path;
        if (path.Length is 0 or > MaxLength || path.Any(char.IsControl) || path.Split('/').Any(s => s is "" or "." or ".."))
        {
            return Invalid("path must be the file's path from the repository's root, such as src/app.cs.");
        }

        if (string.IsNullOrWhiteSpace(reference.Lines))
        {
            return new CodeReference(repo, commit, path);
        }

        var lines = LineRange().Match(reference.Lines.Trim());
        var (from, to) = (Number(lines.Groups[1]), Number(lines.Groups[2]));
        return !lines.Success || from < 1 || (lines.Groups[2].Success && to < from)
            ? Invalid("lines must be a line or a range, such as 10 or 10-20.")
            : new CodeReference(repo, commit, path, to > from ? $"{from}-{to}" : $"{from}");
    }

    public static CodeReferenceResponse WithUrl(CodeReference r) => new(r.Repo, r.Commit, r.Path, r.Lines, UrlOf(r));

    private static string? UrlOf(CodeReference r)
    {
        var host = new Uri(r.Repo).Host;
        bool Is(string name) => host == name + ".com" || host.StartsWith(name + ".", StringComparison.Ordinal);
        var path = string.Join('/', r.Path.Split('/').Select(Uri.EscapeDataString));
        var range = r.Lines?.Split('-');
        return Is("github") ? $"{r.Repo}/blob/{r.Commit}/{path}" + (range is null ? "" : "#L" + string.Join("-L", range))
            : Is("gitlab") ? $"{r.Repo}/-/blob/{r.Commit}/{path}" + (range is null ? "" : "#L" + string.Join('-', range))
            : null;
    }

    /// <summary>
    /// A remote's URL as a web address. A remote often has a token in it (<c>https://user:token@host</c>), which must
    /// never be stored, so only scheme, host, port and path are kept.
    /// </summary>
    private static string? Repo(string? remote)
    {
        remote = remote?.Trim() ?? "";
        if (remote.Length is 0 or > MaxLength)
        {
            return null;
        }

        if (!remote.Contains("://", StringComparison.Ordinal))
        {
            var scp = ScpForm().Match(remote);
            if (!scp.Success)
            {
                return null;
            }

            remote = $"ssh://{scp.Groups[1].Value}/{scp.Groups[2].Value.TrimStart('/')}";
        }

        if (!Uri.TryCreate(remote, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http" or "ssh" or "git") || uri.Host.Length == 0)
        {
            return null;
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        path = path.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? path[..^4] : path;
        var address = uri.Scheme is "https" or "http" ? $"{uri.Scheme}://{uri.Authority}" : $"https://{uri.Host}";
        return path.Trim('/').Length == 0 ? null : (address + path) is { Length: <= MaxLength } repo ? repo : null;
    }

    private static int Number(Group group) => int.TryParse(group.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static IssueError Invalid(string detail) => new("invalid_decision", detail);

    [GeneratedRegex("^([0-9a-f]{40}|[0-9a-f]{64})$")]
    private static partial Regex FullHash();

    [GeneratedRegex(@"^L?(\d{1,9})(?:-L?(\d{1,9}))?$")]
    private static partial Regex LineRange();

    /// <summary><c>git@host:path</c>. A one-letter host is a Windows drive.</summary>
    [GeneratedRegex(@"^(?:[^@\s/]+@)?([A-Za-z0-9][A-Za-z0-9.-]+):([^\s\\]+)$")]
    private static partial Regex ScpForm();
}
