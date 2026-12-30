using Kupro.Api.Data;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Realtime;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Kupro.Api.Features.Decisions;

/// <summary>
/// Decisions on issues (task 091 part 2, ADR-008). Owns Decision and EarlierOutcome. Agents propose; only a person
/// decides, reopens, or changes what a decided one says.
/// </summary>
public sealed class DecisionService(
    IDbContextFactory<KuproDbContext> dbFactory, WorkspaceContext workspace, ActivityLog activity, RealtimeEvents realtime, TimeProvider clock)
{
    private const string Proposed = "decision_proposed";
    private const string Changed = "decision_changed";
    private const string Decided = "decision_decided";
    private const string Reopened = "decision_reopened";

    // ---------------------------------------------------------------- reads

    /// <summary>An issue's decisions by number.</summary>
    public async Task<IssueResult<IReadOnlyList<DecisionResponse>>> ListAsync(string key, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var asked = await IssueKeys.FindOneAsync(db, key, ct);
        if (asked.Error is { } missing)
        {
            return missing;
        }

        var issueId = asked.Value!.Id;
        return await LoadAsync(db, db.Decisions.Where(d => d.IssueId == issueId), ct);
    }

    /// <summary>The decisions of the issues that have any, by issue key. The same queries however many keys.</summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<DecisionResponse>>> GetManyAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var ids = (await IssueKeys.FindAsync(db, keys, ct)).All.Select(i => i.Id).ToList();
        return (await LoadAsync(db, db.Decisions.Where(d => ids.Contains(d.IssueId)), ct))
            .GroupBy(d => d.Key).ToDictionary(g => g.Key, IReadOnlyList<DecisionResponse> (g) => [.. g]);
    }

    /// <summary>How many decisions wait for a person, for the issues that have any, by issue key.</summary>
    public async Task<IReadOnlyDictionary<string, int>> OpenCountsAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        if (keys.Count == 0)
        {
            return new Dictionary<string, int>();
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Issues.Where(i => keys.Contains(i.Key))
            .Join(InState(db, [DecisionState.Open]), i => i.Id, d => d.IssueId, (i, _) => i.Key)
            .GroupBy(k => k).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
    }

    /// <summary>What an issue's detail says about its decisions, by issue id.</summary>
    internal static async Task<ILookup<Guid, DecisionBrief>> BriefsAsync(KuproDbContext db, IReadOnlyCollection<Guid> issueIds, CancellationToken ct)
    {
        var rows = await db.Decisions.AsNoTracking().Where(d => issueIds.Contains(d.IssueId)).OrderBy(d => d.Number)
            .Select(d => new { d.Id, d.IssueId, d.Number, d.Version, d.Question, d.OutcomeText, d.OutcomeReason, d.DecidedAt }).ToListAsync(ct);
        var replacedBy = rows.Count == 0 ? [] : await ReplacedByAsync(db, rows.ConvertAll(d => d.Id), ct);
        return rows.ToLookup(d => d.IssueId, d =>
        {
            var by = replacedBy.GetValueOrDefault(d.Id);
            return new DecisionBrief(DecisionRules.Name(d.Number), DecisionRules.StateOf(d.DecidedAt, by is not null), d.Version, d.Question, d.OutcomeText, d.OutcomeReason, by);
        });
    }

    /// <summary>The decisions in any of <paramref name="states"/>: the one place that says it in SQL.</summary>
    internal static IQueryable<Decision> InState(KuproDbContext db, IReadOnlyCollection<DecisionState> states)
    {
        var (open, decided, replaced) = (states.Contains(DecisionState.Open), states.Contains(DecisionState.Decided), states.Contains(DecisionState.Replaced));
        return db.Decisions.Where(d => db.Decisions.Any(r => r.ReplacesId == d.Id && r.DecidedAt != null) ? replaced : d.DecidedAt == null ? open : decided);
    }

    /// <summary>Ids of the issues with a decision that has <paramref name="text"/> in its question, options or reasons.</summary>
    internal static IQueryable<Guid> IssuesAbout(KuproDbContext db, string text) =>
        db.Decisions
            .Where(d => EF.Property<NpgsqlTsVector>(d, DecisionConfiguration.SearchVector)
                .Matches(EF.Functions.WebSearchToTsQuery("english", text).Or(EF.Functions.WebSearchToTsQuery("danish", text))))
            .Select(d => d.IssueId);

    // ---------------------------------------------------------------- writes

    /// <summary>Adds open decisions to an issue, all or nothing.</summary>
    public Task<IssueResult<IReadOnlyList<DecisionResponse>>> ProposeAsync(string key, IReadOnlyList<ProposeDecisionRequest> items, CancellationToken ct) =>
        InWriteAsync(key, async (db, issue) =>
        {
            if (items.Count is 0 or > DecisionRules.MaxProposed)
            {
                return new IssueError("invalid_decision", $"Send 1 to {DecisionRules.MaxProposed} decisions.");
            }

            var last = await db.Decisions.Where(d => d.IssueId == issue.Id).MaxAsync(d => (int?)d.Number, ct) ?? 0;
            if (last + items.Count > DecisionRules.MaxPerIssue)
            {
                return new IssueError("invalid_decision", $"{issue.Key} has {last} decisions; the most is {DecisionRules.MaxPerIssue}.");
            }

            var added = new List<Decision>();
            for (var n = 0; n < items.Count; n++)
            {
                var where = items.Count > 1 ? $"items[{n}]: " : "";
                var read = DecisionRules.Read(items[n], where);
                if (read.Error is { } invalid)
                {
                    return invalid;
                }

                var replaces = await ReplacedAsync(db, issue, items[n].Replaces, ct);
                if (replaces.Error is { } notThere)
                {
                    return notThere with { Detail = where + notThere.Detail };
                }

                var decision = new Decision
                {
                    Id = Guid.CreateVersion7(),
                    WorkspaceId = workspace.RequireWorkspaceId(),
                    IssueId = issue.Id,
                    Number = last + n + 1,
                    Question = "",
                    WhyItMatters = "",
                    Options = [],
                    ProposedOption = "",
                    ProposalReason = "",
                    ReplacesId = replaces.Value?.Id,
                    CreatedById = workspace.MemberId,
                    Via = workspace.Surface,
                    CreatedAt = clock.GetUtcNow(),
                };
                Write(decision, read.Value!);
                added.Add(decision);
                Record(db, decision, Proposed, decision.Question);
            }

            db.Decisions.AddRange(added);
            return new IssueResult<IReadOnlyList<Guid>>(added.ConvertAll(d => d.Id), null);
        }, ct);

    /// <summary>Changes what a decision says. A new question or new options reopen a decided one.</summary>
    public Task<IssueResult<DecisionResponse>> UpdateAsync(string key, string decision, UpdateDecisionRequest change, CancellationToken ct) =>
        ChangeAsync(key, decision, change.IfVersion, (db, issue, d) =>
        {
            var current = ContentOf(d);
            var read = DecisionRules.Apply(current, change);
            if (read.Error is { } invalid)
            {
                return invalid;
            }

            var next = read.Value!;
            var saysTheSame = next.SaysTheSame(current);
            if (saysTheSame && next.Code.SequenceEqual(current.Code))
            {
                return null;
            }

            if (d.DecidedAt is not null && !saysTheSame && IsAgent)
            {
                return NotHuman($"{Cite(issue, d)} is decided, so only a person can change what it says. Propose a new decision with replaces: \"{Cite(issue, d)}\".");
            }

            var reopens = d.DecidedAt is not null && !next.AsksTheSame(current);
            if (reopens)
            {
                CloseOutcome(db, d);
            }

            if (!next.AsksTheSame(current))
            {
                d.Version++;
            }

            Write(d, next);
            Record(db, d, reopens ? Reopened : Changed, d.Question);
            return null;
        }, ct);

    /// <summary>Records a person's outcome. An agent signed in as that person records what they said.</summary>
    public Task<IssueResult<DecisionResponse>> DecideAsync(string key, string decision, DecideRequest request, CancellationToken ct) =>
        ChangeAsync(key, decision, request.IfVersion, (db, issue, d) =>
        {
            if (IsAgent)
            {
                return NotHuman($"Only a person can decide {Cite(issue, d)}. An agent proposes, and a person picks.");
            }

            if (d.DecidedAt is not null)
            {
                return new IssueError("decision_decided", $"{Cite(issue, d)} is already decided: {d.OutcomeText}. Reopen it first to decide something else.");
            }

            var picked = DecisionRules.Pick(d.Options, request);
            if (picked.Error is { } invalid)
            {
                return invalid;
            }

            (d.OutcomeOption, d.OutcomeText, d.OutcomeReason) = picked.Value!;
            (d.DecidedById, d.DecidedVia, d.DecidedAt) = (workspace.MemberId, workspace.Surface, clock.GetUtcNow());
            Record(db, d, Decided, d.OutcomeText!);
            return null;
        }, ct);

    /// <summary>Takes a decision back. Its outcome stays among the earlier ones.</summary>
    public Task<IssueResult<DecisionResponse>> ReopenAsync(string key, string decision, CancellationToken ct) =>
        ChangeAsync(key, decision, null, (db, issue, d) =>
        {
            if (IsAgent)
            {
                return NotHuman($"Only a person can reopen {Cite(issue, d)}.");
            }

            if (d.DecidedAt is null)
            {
                return new IssueError("decision_not_decided", $"{Cite(issue, d)} is open already.");
            }

            CloseOutcome(db, d);
            Record(db, d, Reopened, d.Question);
            return null;
        }, ct);

    /// <summary>
    /// The issues an import may bring decisions to: those without any. One that has some got them from an earlier run, or
    /// someone has started here since. Locks them, as a proposal does, so nobody can start before the caller commits.
    /// </summary>
    internal static async Task<HashSet<Guid>> LockWithoutDecisionsAsync(KuproDbContext db, IReadOnlyCollection<Guid> issueIds, CancellationToken ct)
    {
        var ids = issueIds.Distinct().ToArray();
        var free = (await db.Database.SqlQuery<Guid>(
            $"SELECT id FROM issues WHERE id = ANY({ids}) AND workspace_id = {db.CurrentWorkspaceId} ORDER BY id FOR NO KEY UPDATE").ToListAsync(ct)).ToHashSet();
        // A statement of its own, after the lock: it sees what a proposal committed while this waited.
        free.ExceptWith(await db.Decisions.Where(d => ids.Contains(d.IssueId)).Select(d => d.IssueId).Distinct().ToListAsync(ct));
        return free;
    }

    /// <summary>
    /// Adds an import's decisions to the caller's context, so they commit with its batch. Only for issues from
    /// <see cref="LockWithoutDecisionsAsync"/>.
    /// </summary>
    internal void AddImported(KuproDbContext db, IReadOnlyList<ImportedDecision> decisions)
    {
        foreach (var (decision, earlier) in decisions)
        {
            decision.WorkspaceId = workspace.RequireWorkspaceId();
            db.Decisions.Add(decision);
            foreach (var outcome in earlier)
            {
                (outcome.WorkspaceId, outcome.DecisionId) = (decision.WorkspaceId, decision.Id);
                db.EarlierOutcomes.Add(outcome);
            }
        }
    }

    private bool IsAgent => workspace.AgentName is not null;

    private static IssueError NotHuman(string detail) => new("decision_not_human", detail);

    private static string Cite(FoundIssue issue, Decision d) => $"{issue.Key} {DecisionRules.Name(d.Number)}";

    private static DecisionContent ContentOf(Decision d) =>
        new(d.Question, d.WhyItMatters, d.Options, new DecisionProposal(d.ProposedOption, d.ProposalReason), d.RevisitIf, d.Code);

    private static void Write(Decision d, DecisionContent content)
    {
        (d.Question, d.WhyItMatters, d.Options, (d.ProposedOption, d.ProposalReason), d.RevisitIf, d.Code) = content;
    }

    private void Record(KuproDbContext db, Decision d, string kind, string text) =>
        activity.Record(db, d.IssueId, kind, new { decision = DecisionRules.Name(d.Number), text });

    private void CloseOutcome(KuproDbContext db, Decision d)
    {
        db.EarlierOutcomes.Add(new EarlierOutcome
        {
            Id = Guid.CreateVersion7(),
            WorkspaceId = d.WorkspaceId,
            DecisionId = d.Id,
            Option = d.OutcomeOption,
            Text = d.OutcomeText!,
            Reason = d.OutcomeReason!,
            DecidedById = d.DecidedById!.Value,
            DecidedVia = d.DecidedVia!.Value,
            DecidedAt = d.DecidedAt!.Value,
            ReopenedById = workspace.MemberId,
            ReopenedAt = clock.GetUtcNow(),
        });
        (d.OutcomeOption, d.OutcomeText, d.OutcomeReason, d.DecidedById, d.DecidedVia, d.DecidedAt) = (null, null, null, null, null, null);
    }

    /// <summary>The decision a new one replaces, or why it can't.</summary>
    private static async Task<IssueResult<Decision?>> ReplacedAsync(KuproDbContext db, FoundIssue issue, string? reference, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            return new IssueResult<Decision?>(null, null);
        }

        if (DecisionRules.ParseReference(reference) is not var (key, number))
        {
            return new IssueError("invalid_decision", "replaces must be a decision: D1 on this issue, or KUP-12 D1.");
        }

        var on = key is null ? issue : await IssueKeys.FindOneAsync(db, key, ct);
        return on.Error is { } missing ? missing : await FindAsync(db, on.Value!, number, DecisionRules.Name(number), ct)!;
    }

    /// <summary>The decision to change. One that was replaced no longer changes.</summary>
    private static async Task<IssueResult<Decision?>> FindAsync(KuproDbContext db, FoundIssue issue, int? number, string asked, CancellationToken ct)
    {
        if (await db.Decisions.SingleOrDefaultAsync(d => d.IssueId == issue.Id && d.Number == number, ct) is not { } found)
        {
            return new IssueError("decision_not_found", $"{issue.Key} has no decision {asked}.");
        }

        return (await ReplacedByAsync(db, [found.Id], ct)).GetValueOrDefault(found.Id) is { } by
            ? new IssueError("decision_replaced", $"{Cite(issue, found)} was replaced by {by}. Use that one.")
            : found;
    }

    private async Task<IssueResult<DecisionResponse>> ChangeAsync(
        string key, string decision, int? ifVersion, Func<KuproDbContext, FoundIssue, Decision, IssueError?> change, CancellationToken ct)
    {
        var changed = await InWriteAsync(key, async (db, issue) =>
        {
            var found = await FindAsync(db, issue, DecisionRules.ParseNumber(decision), decision, ct);
            if (found.Error is { } missing)
            {
                return missing;
            }

            var d = found.Value!;
            if (ifVersion is { } expected && expected != d.Version)
            {
                return new IssueError("decision_changed", $"{Cite(issue, d)} is at version {d.Version}, not {expected}: its question or options have changed. Read it again first.");
            }

            return change(db, issue, d) is { } refused ? refused : new IssueResult<IReadOnlyList<Guid>>([d.Id], null);
        }, ct);
        return changed.Error is { } error ? error : changed.Value![0];
    }

    /// <summary>
    /// Runs a write in one transaction with the issue locked, so numbers don't collide and a decision can't change while
    /// someone decides it, then answers with the decisions it names.
    /// </summary>
    private async Task<IssueResult<IReadOnlyList<DecisionResponse>>> InWriteAsync(
        string key, Func<KuproDbContext, FoundIssue, Task<IssueResult<IReadOnlyList<Guid>>>> write, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        IssueResult<IReadOnlyList<Guid>> result = default;
        // The attempt's activity entry. If it is stored, the commit went through and only its answer was lost: running the
        // write again would propose twice, or refuse to decide what it just decided.
        Guid? written = null;
        try
        {
            await db.Database.CreateExecutionStrategy().ExecuteAsync<object?, bool>(null, async (_, _, _) =>
            {
                db.ChangeTracker.Clear();
                written = null;
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var asked = await IssueKeys.FindOneAsync(db, key, ct);
                if (asked.Error is { } missing)
                {
                    result = missing;
                    return false;
                }

                var issue = asked.Value!;
                var locked = await db.Database.SqlQuery<Guid>(
                    $"SELECT id FROM issues WHERE id = {issue.Id} AND workspace_id = {db.CurrentWorkspaceId} FOR NO KEY UPDATE").ToListAsync(ct);
                if (locked.Count == 0)
                {
                    result = await IssueKeys.MissingAsync(db, issue.Key, ct);
                    return false;
                }

                result = await write(db, issue);
                if (result.Error is null)
                {
                    written = db.ChangeTracker.Entries<ActivityEntry>().Select(e => (Guid?)e.Entity.Id).FirstOrDefault();
                    await db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);
                }

                return true;
            }, async (_, _, _) => new ExecutionResult<bool>(written is { } id && await db.Activity.AnyAsync(a => a.Id == id, ct), true), ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            return new IssueError("decision_not_found", "The decision this one replaces was deleted with its issue just now.");
        }

        if (result.Error is { } error)
        {
            return error;
        }

        var ids = result.Value!;
        var decisions = await LoadAsync(db, db.Decisions.Where(d => ids.Contains(d.Id)), ct);
        if (decisions.Count == 0)
        {
            return await IssueKeys.MissingAsync(db, key, ct);
        }

        // The state of a decision this one replaces follows from it, so that one's issue changes too.
        var replaced = decisions.Select(d => d.Replaces is { } r && DecisionRules.ParseReference(r) is var (on, _) ? on : null).OfType<string>();
        foreach (var changed in replaced.Append(decisions[0].Key).Distinct())
        {
            await realtime.ChangedAsync(ChangeTopic.Issue, changed);
        }

        return decisions;
    }

    // ---------------------------------------------------------------- loading

    /// <summary>For each decision that a decided one replaces, that one as <c>KUP-12 D2</c>; the latest when there are several.</summary>
    private static async Task<Dictionary<Guid, string>> ReplacedByAsync(KuproDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        (await db.Decisions.AsNoTracking().Where(d => d.ReplacesId != null && ids.Contains(d.ReplacesId.Value) && d.DecidedAt != null)
            .Join(db.Issues, d => d.IssueId, i => i.Id, (d, i) => new { ReplacedId = d.ReplacesId!.Value, i.Key, d.Number, d.DecidedAt })
            .ToListAsync(ct))
        .GroupBy(r => r.ReplacedId)
        .ToDictionary(g => g.Key, g => g.MaxBy(r => r.DecidedAt)! is var r ? $"{r.Key} {DecisionRules.Name(r.Number)}" : "");

    private static async Task<List<DecisionResponse>> LoadAsync(KuproDbContext db, IQueryable<Decision> query, CancellationToken ct)
    {
        var rows = await query.AsNoTracking().Join(db.Issues, d => d.IssueId, i => i.Id, (d, i) => new { Decision = d, i.Key })
            .OrderBy(r => r.Key).ThenBy(r => r.Decision.Number).ToListAsync(ct);
        if (rows.Count == 0)
        {
            return [];
        }

        var ids = rows.ConvertAll(r => r.Decision.Id);
        var replacedBy = await ReplacedByAsync(db, ids, ct);
        var replacesIds = rows.Select(r => r.Decision.ReplacesId).OfType<Guid>().Distinct().ToList();
        var replaces = replacesIds.Count == 0 ? [] : await db.Decisions.AsNoTracking().Where(d => replacesIds.Contains(d.Id))
            .Join(db.Issues, d => d.IssueId, i => i.Id, (d, i) => new { d.Id, i.Key, d.Number })
            .ToDictionaryAsync(r => r.Id, r => $"{r.Key} {DecisionRules.Name(r.Number)}", ct);
        var earlier = (await db.EarlierOutcomes.AsNoTracking().Where(o => ids.Contains(o.DecisionId)).OrderBy(o => o.ReopenedAt).ToListAsync(ct))
            .ToLookup(o => o.DecisionId);
        var members = await MemberRefs.ByIdAsync(db,
            rows.SelectMany(r => new[] { r.Decision.CreatedById, r.Decision.DecidedById ?? r.Decision.CreatedById })
                .Concat(earlier.SelectMany(g => g).SelectMany(o => new[] { o.DecidedById, o.ReopenedById })), ct);

        return rows.ConvertAll(r =>
        {
            var d = r.Decision;
            var by = replacedBy.GetValueOrDefault(d.Id);
            return new DecisionResponse(
                r.Key,
                DecisionRules.Name(d.Number),
                DecisionRules.StateOf(d.DecidedAt, by is not null),
                d.Version,
                d.Question,
                d.WhyItMatters,
                [.. d.Options.Select((o, n) => new DecisionOptionResponse(DecisionRules.Letter(n), o.Title, o.Gives, o.Costs))],
                new DecisionProposal(d.ProposedOption, d.ProposalReason),
                d.DecidedAt is { } at ? new DecisionOutcome(d.OutcomeOption, d.OutcomeText!, d.OutcomeReason!, members[d.DecidedById!.Value], d.DecidedVia!.Value, at) : null,
                d.RevisitIf,
                [.. d.Code.Select(CodeReferences.WithUrl)],
                d.ReplacesId is { } replaced ? replaces.GetValueOrDefault(replaced) : null,
                by,
                [.. earlier[d.Id].Select(o => new EarlierDecisionOutcome(
                    new DecisionOutcome(o.Option, o.Text, o.Reason, members[o.DecidedById], o.DecidedVia, o.DecidedAt), members[o.ReopenedById], o.ReopenedAt))],
                members[d.CreatedById],
                d.Via,
                d.CreatedAt);
        });
    }
}

/// <summary>A decision from an import, with its earlier outcomes. The service sets their workspace.</summary>
internal sealed record ImportedDecision(Decision Decision, IReadOnlyList<EarlierOutcome> Earlier);
