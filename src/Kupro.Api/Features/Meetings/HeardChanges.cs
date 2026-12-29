using System.Globalization;
using System.Text.RegularExpressions;
using Kupro.Api.Data;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Sprints;
using Kupro.Api.Features.Voice;
using Kupro.Api.Features.Workspaces;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Meetings;

/// <summary>Where something was said: what "this one", "me", "next sprint" and loose words can mean.</summary>
/// <param name="ProjectId">Whose sprints and issues are meant when the words don't say; null for every project.</param>
/// <param name="MemberId">Who "me" is.</param>
/// <param name="OnScreen">Key of the issue "this one" points at; null in a meeting.</param>
/// <param name="Titles">Issues whose titles words are matched with before searching; null to only search.</param>
public sealed record HeardScope(Guid? ProjectId, string? ProjectKey, Guid MemberId, string? OnScreen = null, IReadOnlyList<IssueHint>? Titles = null);

/// <summary>A heard action made concrete: values canonical, with the texts people read.</summary>
/// <param name="Issue">The target; null for a new issue, when several match, and when no issue matches the words.</param>
/// <param name="Candidates">The issues the words may mean, when there is more than one.</param>
/// <param name="Before">The field's value now; null for a comment, a new issue, or without a target.</param>
/// <param name="Confidence">As heard, but never sure when the target isn't.</param>
public sealed record HeardChange(
    Guid? IssueId,
    IssueRef? Issue,
    IReadOnlyList<IssueRef> Candidates,
    ProposalOperation Operation,
    string Value,
    string? ValueDisplay,
    string? Before,
    string? BeforeDisplay,
    double Confidence);

/// <summary>Why a heard action gave no change.</summary>
public enum HeardNothing
{
    None,

    /// <summary>A key that isn't in this workspace, or a value that means nothing here.</summary>
    NotFound,

    /// <summary>A rename to the title the issue has.</summary>
    Unchanged,
}

/// <summary>What a model is told about the workspace, so it recognises what is said.</summary>
public sealed record HeardHints(IReadOnlyList<IssueHint> Issues, IReadOnlyList<string> People, IReadOnlyList<string> Sprints);

/// <summary>
/// Turns a heard action into the change it means, for the meeting agent and voice control alike (task 082). Issues are
/// matched by our own lookup, never by the model. What may be applied without asking is up to the caller.
/// </summary>
public sealed partial class HeardChanges(IssueService issues)
{
    private const int MaxTitle = 500;

    /// <summary>The most confidence a change can have while its issue is unknown: below what applies on its own.</summary>
    private const double UnsureIssue = 0.5;

    /// <summary>
    /// The change, or why there is none. Words that match no issue still give a change, with neither a target nor
    /// candidates, so a person can pick the issue.
    /// </summary>
    public async Task<(HeardChange? Change, HeardNothing Why)> ResolveAsync(KuproDbContext db, ExtractedAction action, HeardScope scope, CancellationToken ct)
    {
        var isNew = action.Operation == ProposalOperation.CreateIssue;
        if ((isNew ? [] : await IssuesAsync(db, action.IssueReference.Trim(), scope, ct)) is not { } keys)
        {
            return (null, HeardNothing.NotFound);
        }

        var rows = keys.Count == 0 ? [] : await db.Issues.AsNoTracking().Where(i => keys.Contains(i.Key))
            .Select(i => new { i.Id, i.ProjectId, Ref = new IssueRef(i.Key, i.Title, i.Type, i.State) }).ToListAsync(ct);
        var target = keys.Count == 1 ? rows.SingleOrDefault() : null;

        // "Next sprint" is the target issue's own project's.
        if (await NormalizeAsync(db, target?.ProjectId ?? scope.ProjectId, scope.MemberId, action.Operation, action.Value, ct) is not { } value)
        {
            return (null, HeardNothing.NotFound);
        }

        var before = target is null ? null : await ProposalValues.CurrentAsync(db, target.Id, action.Operation, ct);
        if (action.Operation == ProposalOperation.Title && before == value)
        {
            return (null, HeardNothing.Unchanged);
        }

        var ids = ProposalValues.Ids([value, before]);
        var sprints = action.Operation == ProposalOperation.Sprint && ids.Count > 0
            ? await db.Sprints.AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct) : [];
        var members = action.Operation == ProposalOperation.Assignee && ids.Count > 0 ? await MemberRefs.ByIdAsync(db, ids, ct) : [];
        return (new HeardChange(
            target?.Id,
            target?.Ref,
            target is not null ? [] : keys.Select(k => rows.FirstOrDefault(r => r.Ref.Key == k)?.Ref).OfType<IssueRef>().ToList(),
            action.Operation,
            value,
            ProposalValues.Display(action.Operation, value, sprints, members),
            before,
            ProposalValues.Display(action.Operation, before, sprints, members),
            target is null && !isNew ? Math.Min(action.Confidence, UnsureIssue) : action.Confidence), HeardNothing.None);
    }

    /// <summary>
    /// A value a person typed for a change, made canonical, or null if it can't be resolved. Sprints are those of the
    /// issue's own project, or of <paramref name="projectId"/> while there is no issue.
    /// </summary>
    public static async Task<string?> ValueAsync(KuproDbContext db, Guid? issueId, Guid projectId, Guid memberId, ProposalOperation operation,
        string raw, CancellationToken ct)
    {
        var own = issueId is null ? null : await db.Issues.Where(i => i.Id == issueId).Select(i => (Guid?)i.ProjectId).SingleOrDefaultAsync(ct);
        return await NormalizeAsync(db, own ?? projectId, memberId, operation, raw, ct);
    }

    /// <summary>An open sprint of a project by <c>next</c>, <c>current</c>, id or name.</summary>
    public static async Task<Guid?> SprintAsync(KuproDbContext db, Guid projectId, string value, CancellationToken ct)
    {
        var sprints = db.Sprints.Where(s => s.ProjectId == projectId && s.State != SprintState.Closed);
        // The name itself, in any case: "Sprint_1" isn't "Sprint 1".
        var name = value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        return value.ToLowerInvariant() switch
        {
            "next" => await sprints.Where(s => s.State == SprintState.Planned).OrderBy(s => s.StartDate).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct),
            "current" or "active" => await sprints.Where(s => s.State == SprintState.Active).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct),
            _ when Guid.TryParse(value, out var id) => await sprints.Where(s => s.Id == id).Select(s => (Guid?)s.Id).SingleOrDefaultAsync(ct),
            _ => await sprints.Where(s => EF.Functions.ILike(s.Name, name, "\\")).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct),
        };
    }

    /// <summary>
    /// The open issues most likely to be talked about (in a sprint first, then the latest changed), the people and the
    /// project's open sprints.
    /// </summary>
    /// <param name="projectId">Null for the issues of every project, and no sprints.</param>
    /// <param name="saidKeys">Keys that were said: added whatever their project and state.</param>
    public static async Task<HeardHints> HintsAsync(KuproDbContext db, Guid? projectId, IReadOnlyList<MemberRef> people, int issueLimit,
        IReadOnlyList<string> saidKeys, CancellationToken ct)
    {
        var active = new[] { IssueState.Backlog, IssueState.Todo, IssueState.InProgress, IssueState.InReview };
        var hints = await db.Issues.AsNoTracking()
            .Where(i => (projectId == null || i.ProjectId == projectId) && active.Contains(i.State))
            .OrderByDescending(i => i.SprintId != null).ThenByDescending(i => i.UpdatedAt).Take(issueLimit)
            .Select(i => new { i.Key, i.Title, i.State, i.AssigneeId })
            .ToListAsync(ct);
        var missing = (await IssueKeys.FindAsync(db, saidKeys.Where(k => !hints.Exists(h => h.Key.Equals(k, StringComparison.OrdinalIgnoreCase))), ct))
            .All.Where(i => !hints.Exists(h => h.Key == i.Key)).Select(i => i.Id).ToList();
        if (missing.Count > 0)
        {
            hints.AddRange(await db.Issues.AsNoTracking().Where(i => missing.Contains(i.Id))
                .Select(i => new { i.Key, i.Title, i.State, i.AssigneeId }).ToListAsync(ct));
        }

        var sprints = projectId is null ? [] : await db.Sprints.AsNoTracking()
            .Where(s => s.ProjectId == projectId && s.State != SprintState.Closed)
            .OrderBy(s => s.StartDate).Select(s => s.Name).ToListAsync(ct);
        // Sorted by key, not recency, so an issue updated mid-meeting doesn't reshuffle the cached prompt prefix.
        return new HeardHints(
            hints.OrderBy(h => h.Key, StringComparer.Ordinal)
                .Select(h => new IssueHint(h.Key, h.Title, ProposalValues.Camel(h.State), people.FirstOrDefault(p => p.Id == h.AssigneeId)?.Name)).ToList(),
            people.Where(p => p.Kind == MemberKind.Human).Select(p => p.Name).ToList(),
            sprints);
    }

    /// <summary>
    /// Keys of the issues a reference may mean: one is the target, several are candidates (never a guess), none is no
    /// match. Null for a key that isn't here: that is not found, never a search that turns up a similar key.
    /// </summary>
    private async Task<IReadOnlyList<string>?> IssuesAsync(KuproDbContext db, string reference, HeardScope scope, CancellationToken ct)
    {
        if (reference.Length == 0 || ThisOne().IsMatch(reference))
        {
            return scope.OnScreen is { } onScreen ? [onScreen] : [];
        }

        // As it was said: an old key is stored the way its source wrote it, which may not be upper case.
        var said = Key().Matches(reference).Select(m => m.Value).Distinct().ToList();
        if (said.Count > 0)
        {
            // An imported issue also answers to the key it had before.
            var known = await IssueKeys.FindAsync(db, said, ct);
            if (OnlyKey().IsMatch(reference))
            {
                return known.All is { Count: > 0 } all ? all.Select(i => i.Key).ToList() : null;
            }

            // Among other words a key only rules out: "the follow-up on KUP-1" is another issue, but "the KUP-99 bug" is
            // none when KUP-99 isn't here. "UTF-8" is no key as long as no project is called UTF.
            var prefixes = said.Where(k => known.Find(k) is null).Select(k => k[..k.LastIndexOf('-')].ToUpperInvariant()).ToList();
            if (prefixes.Count > 0 && await db.Projects.AnyAsync(p => prefixes.Contains(p.Key), ct))
            {
                return null;
            }
        }

        if (scope.Titles is { } titles && VoiceReader.MatchTitles(reference, titles, out _) is { Count: > 0 } matches)
        {
            return matches;
        }

        var words = Article().Replace(reference, "").Trim();
        if (words.Length < 2)
        {
            return [];
        }

        var found = await issues.FindTextAsync(words, new IssueQuery
        {
            Project = scope.ProjectKey is null ? null : [scope.ProjectKey],
            State = [IssueState.Backlog, IssueState.Todo, IssueState.InProgress, IssueState.InReview],
            Limit = ProposalValues.MaxCandidates,
        }, ct);
        return found.Value?.Items.Select(i => i.Key).ToList() ?? [];
    }

    /// <summary>Canonical value for an operation, or null if it can't be resolved. Without a project only the sprint <c>none</c> resolves.</summary>
    private static async Task<string?> NormalizeAsync(KuproDbContext db, Guid? projectId, Guid memberId, ProposalOperation operation,
        string? raw, CancellationToken ct)
    {
        var value = raw?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        var none = value.Equals("none", StringComparison.OrdinalIgnoreCase);
        switch (operation)
        {
            case ProposalOperation.State:
                return Enum.TryParse<IssueState>(value.Replace(" ", ""), ignoreCase: true, out var state) && Enum.IsDefined(state)
                    ? ProposalValues.Camel(state)
                    : null;
            case ProposalOperation.Estimate:
                return none ? "none"
                    : decimal.TryParse(value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var hours) && hours is >= 0 and <= 100_000
                        ? hours.ToString(CultureInfo.InvariantCulture)
                        : null;
            case ProposalOperation.Comment:
                return ProposalValues.Truncate(value, 4000);
            case ProposalOperation.CreateIssue:
                return ProposalValues.Truncate(value, MaxTitle);
            case ProposalOperation.Title:
                // One line, and trimmed again: the issue update trims too, and undo compares with what it stored.
                return ProposalValues.Truncate(Whitespace().Replace(ProposalValues.Unquote(value), " "), MaxTitle).Trim() is { Length: > 0 } title ? title : null;
            case ProposalOperation.Sprint:
                return none ? "none" : projectId is { } project ? (await SprintAsync(db, project, value, ct))?.ToString() : null;
            case ProposalOperation.Assignee:
                return none ? "none"
                    : value.Equals("me", StringComparison.OrdinalIgnoreCase) || value.Equals("mig", StringComparison.OrdinalIgnoreCase) ? memberId.ToString()
                    : ProposalValues.MatchPerson(await ProposalValues.PeopleAsync(db, ct), value)?.Id.ToString();
            default:
                return null;
        }
    }

    /// <summary>"this one", "it", "den her": the issue on screen.</summary>
    [GeneratedRegex(@"^(?:this(?:\s+(?:one|issue|ticket|task))?|it|den\s+her|det\s+her|denne(?:\s+(?:sag|opgave))?)$", RegexOptions.IgnoreCase)]
    internal static partial Regex ThisOne();

    /// <summary>Nothing but a key, also as "the KUP-12 issue" or "opgave KUP-12".</summary>
    [GeneratedRegex(@"^(?:(?:the|den|det)\s+)?(?:(?:issue|ticket|task|opgaven?|sag(?:en)?)\s+)?[A-Z][A-Z0-9]{1,9}-\d+(?:\s+(?:issue|ticket|task|opgaven?|sag(?:en)?))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OnlyKey();

    [GeneratedRegex(@"\b[A-Z][A-Z0-9]{1,9}-\d+\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Key();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"^(?:the|den|det)\s+|\s+(?:issue|ticket|task|opgave|sag)$", RegexOptions.IgnoreCase)]
    private static partial Regex Article();
}
