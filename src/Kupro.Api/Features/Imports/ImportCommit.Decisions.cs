using Kupro.Api.Data;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Decisions;
using Kupro.Import.Snapshot;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Imports;

/// <summary>Decisions from a Kupro export or a snapshot (task 091, ADR-019 History).</summary>
public sealed partial class ImportCommit
{
    private const int DecisionBatch = 100;

    private async Task WriteDecisionsAsync(SnapshotReader snapshot, ImportReferences references, CancellationToken ct)
    {
        // Whole items per batch: an issue that has decisions is one an earlier batch or run finished.
        var batch = new List<SourceDecision>();
        var seen = new HashSet<SourceDecisionRef>();
        var replacements = new Dictionary<SourceDecisionRef, (SourceDecision New, SourceDecisionRef Old)>();
        var leftOut = 0;
        await foreach (var decision in snapshot.ReadDecisionsAsync(ct))
        {
            if (IssueOf(decision.Item) is null)
            {
                continue;
            }

            // A folded checklist item's D1 would be a second D1 on the issue that holds it.
            var self = new SourceDecisionRef { Item = decision.Item, Number = decision.Number };
            if (_fit.HolderOf(decision.Item) != decision.Item || ReadDecision(decision, references, _ => Guid.Empty) is null || !seen.Add(self))
            {
                leftOut++;
                continue;
            }

            if (batch.Count >= DecisionBatch && batch[^1].Item != decision.Item)
            {
                await WriteDecisionBatchAsync(batch, references, ct);
                batch.Clear();
            }

            batch.Add(decision);
            if (decision.Replaces is { } replaced && _fit.HolderOf(replaced.Item) == replaced.Item && IssueOf(replaced.Item) is not null)
            {
                replacements.Add(self, (decision, replaced));
            }
        }

        if (batch.Count > 0)
        {
            await WriteDecisionBatchAsync(batch, references, ct);
        }

        // Absolute, not added: a resumed run reads them all again.
        _counts.DecisionsLeftOut = leftOut;

        // Last, since a decision can replace one on an issue that comes later in the snapshot.
        foreach (var links in replacements.Where(r => !ReplacesItself(r.Key)).Select(r => r.Value).Chunk(DecisionBatch))
        {
            await WriteAsync(db => LinkReplacedAsync(db, links, ct), ct);
        }

        bool ReplacesItself(SourceDecisionRef start)
        {
            var passed = new HashSet<SourceDecisionRef>();
            var at = start;
            while (replacements.TryGetValue(at, out var link) && passed.Add(at))
            {
                at = link.Old;
                if (at == start)
                {
                    return true;
                }
            }

            return false;
        }
    }

    private async Task WriteDecisionBatchAsync(List<SourceDecision> batch, ImportReferences references, CancellationToken ct)
    {
        var newPeople = new Dictionary<string, Guid?>(StringComparer.Ordinal);
        var delta = new ImportRunCounts();
        await WriteAsync(async db =>
        {
            newPeople.Clear();
            delta = new ImportRunCounts();
            // First, so a re-run doesn't ask who wrote decisions it won't write.
            var free = await DecisionService.LockWithoutDecisionsAsync(db, [.. batch.Select(d => IssueOf(d.Item)!.Value)], ct);
            var fresh = batch.Where(d => free.Contains(IssueOf(d.Item)!.Value)).ToList();
            var people = fresh.SelectMany(d => d.Earlier.Append(d.Outcome).OfType<SourceDecisionOutcome>()
                .SelectMany(o => new[] { o.Author, o.ReopenedBy }).Append(d.Author));
            var actor = await ActorsAsync(db, people, newPeople, delta, ct);
            decisions.AddImported(db, [.. fresh.Select(d => ReadDecision(d, references, id => actor(id).Id)).OfType<ImportedDecision>()]);
            await SaveCountsAsync(db, delta, ct);
        }, ct);

        Merge(newPeople);
        _counts.Add(delta);
    }

    /// <summary>The decision as Kupro keeps it; null when it breaks the rules one made here has to meet.</summary>
    private ImportedDecision? ReadDecision(SourceDecision source, ImportReferences references, Func<string?, Guid> member)
    {
        // A number no issue here could reach would leave no room to propose after it.
        if (source.Number is < 1 or > DecisionRules.MaxPerIssue)
        {
            return null;
        }

        string Text(string text, int max = DecisionRules.MaxText) => ImportDescription.Cut(references.Rewrite(text, source.Item) ?? "", max);

        var content = DecisionRules.Read(new ProposeDecisionRequest(
            Text(source.Question, DecisionRules.MaxQuestion),
            Text(source.WhyItMatters),
            // The reader lets a null in a list through; the rules refuse it.
            [.. source.Options.Select(o => o is null ? null! : new DecisionOption(Text(o.Title, DecisionRules.MaxTitle), Text(o.Gives), Text(o.Costs)))],
            new DecisionProposal(source.ProposedOption, Text(source.ProposalReason)),
            source.RevisitIf is { } revisit ? Text(revisit) : null,
            [.. source.Code.Select(c => c is null ? null! : new CodeReference(c.Repo, c.Commit, c.Path, c.Lines))]));
        if (content.Error is not null)
        {
            return null;
        }

        var said = content.Value!;
        var decision = new Decision
        {
            Id = Guid.CreateVersion7(),
            IssueId = IssueOf(source.Item)!.Value,
            Number = source.Number,
            Question = said.Question,
            WhyItMatters = said.WhyItMatters,
            Options = said.Options,
            ProposedOption = said.Proposal.Option,
            ProposalReason = said.Proposal.Reason,
            RevisitIf = said.RevisitIf,
            Code = said.Code,
            CreatedById = member(source.Author),
            Via = Surface.Import,
            CreatedAt = source.Created.ToUniversalTime(),
        };
        if (source.Outcome is { } outcome)
        {
            var picked = DecisionRules.Pick(said.Options, new DecideRequest(Text(outcome.Reason), outcome.Option, outcome.Option is null ? Text(outcome.Text) : null));
            if (picked.Error is not null)
            {
                // Without its outcome it would say that it is still open.
                return null;
            }

            (decision.OutcomeOption, decision.OutcomeText, decision.OutcomeReason) = picked.Value!;
            (decision.DecidedById, decision.DecidedVia, decision.DecidedAt) = (member(outcome.Author), Surface.Import, outcome.Created.ToUniversalTime());
        }

        return new ImportedDecision(decision, [.. source.Earlier.OfType<SourceDecisionOutcome>().Select(o => new EarlierOutcome
        {
            Id = Guid.CreateVersion7(),
            Option = o.Option is { Length: 1 } letter ? letter : null,
            Text = Text(o.Text),
            Reason = Text(o.Reason),
            DecidedById = member(o.Author),
            DecidedVia = Surface.Import,
            DecidedAt = o.Created.ToUniversalTime(),
            ReopenedById = member(o.ReopenedBy),
            ReopenedAt = (o.Reopened ?? o.Created).ToUniversalTime(),
        })]);
    }

    /// <summary>
    /// Links imported decisions to the ones they replace. Never to a newer one. Times can be equal, since some sources keep
    /// whole seconds; the caller has dropped the links that go round.
    /// </summary>
    private async Task LinkReplacedAsync(KuproDbContext db, (SourceDecision New, SourceDecisionRef Old)[] links, CancellationToken ct)
    {
        var issueIds = links.SelectMany(l => new[] { IssueOf(l.New.Item)!.Value, IssueOf(l.Old.Item)!.Value }).Distinct().ToList();
        var found = await db.Decisions.Where(d => issueIds.Contains(d.IssueId) && d.Via == Surface.Import)
            .ToDictionaryAsync(d => (d.IssueId, d.Number), ct);
        foreach (var (source, old) in links)
        {
            if (found.TryGetValue((IssueOf(source.Item)!.Value, source.Number), out var decision)
                && found.TryGetValue((IssueOf(old.Item)!.Value, old.Number), out var replaced)
                && (replaced.CreatedAt < decision.CreatedAt
                    || (replaced.CreatedAt == decision.CreatedAt && (replaced.IssueId != decision.IssueId || replaced.Number < decision.Number))))
            {
                decision.ReplacesId = replaced.Id;
            }
        }
    }
}
