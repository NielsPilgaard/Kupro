using Kupro.Api.Features.Meetings;

namespace Kupro.Api.Features.Voice;

/// <summary>What a command Kupro didn't understand came close to (task 048 §5), as commands the offline reader understands.</summary>
/// <param name="Suggestion">The command it was probably meant as ("markér KCM-1 som færdig"); null when nothing came close.</param>
/// <param name="Examples">Up to two commands to try that follow what was tried, with keys from this workspace.</param>
public sealed record VoiceNearMiss(string? Suggestion, IReadOnlyList<string> Examples);

internal static partial class VoiceReader
{
    private const int MaxExamples = 2;

    /// <summary>
    /// For a command read as nothing: a change heard without its issue, or an issue or page said with a word that is
    /// one letter or two off ("markér den som fædig", "åbn indstilinger"), becomes a suggestion; the examples follow what
    /// was tried (a navigation word gets pages). Every command returned is read back and kept only when the offline
    /// reader understands it as meant, so a tap on it works. A question or a negation gets no change to try (D4).
    /// </summary>
    public static VoiceNearMiss NearMiss(VoiceContext context)
    {
        var (text, polite) = Opening(context.Utterance);
        if (text.Length == 0)
        {
            return new VoiceNearMiss(null, []);
        }

        var da = context.Language == "da";
        var t = Tokenize(text);
        var used = new bool[t.Count];
        Consume(t, used, Fillers);
        var quiet = (!polite && IsQuestion(text)) || t.Any(x => Negations.Contains(x.Word)) || Consume(t, used, NegationPhrases);
        // Places first: "take me to" is no "take".
        var placeVerb = Consume(t, used, NavVerbs) | Consume(t, used, HowTo) | Consume(t, used, Wishes);
        var changeVerb = Consume(t, used, MoveVerbs) | Consume(t, used, AssignVerbs) | Consume(t, used, TakeVerbs) | Consume(t, used, EstimateVerbs);
        var page = FuzzyPage(t, used, context);

        // A key that was said and is in this workspace: the issue tried, and the one examples use.
        var said = t.Where(x => x.IsKey).Select(x => x.Raw.ToUpperInvariant()).FirstOrDefault(k => context.Issues.Any(h => h.Key == k));
        var example = said ?? context.CurrentIssue?.Key ?? (context.Issues.Count > 0 ? context.Issues[0].Key : null);
        var clause = Analyze(text, context);
        (ProposalOperation Op, string? Value, string? Word) change = clause.Ops is [var (op0, value0), ..] ? (op0, value0, null) : FuzzyState(clause.Content);

        Command? suggestion = null;
        List<Command?> examples;
        if (quiet)
        {
            examples = [Opens(example), Page(VoiceView.MyIssues)];
        }
        // "Vis de færdige" looks for a place: a state word alone is no change when a place was asked for.
        else if (changeVerb || (change.Value is not null && !placeVerb))
        {
            // A key said that isn't here is no issue on screen; a state the issue already has is no change to offer.
            if (change.Value is not null && t.Where(x => x.IsKey).All(x => context.Issues.Any(h => h.Key.Equals(x.Raw, StringComparison.OrdinalIgnoreCase)))
                && Issue(context, clause, said, change.Word) is { } issue
                && !(change.Op == ProposalOperation.State && StateOf(context, issue) == change.Value))
            {
                suggestion = Change(change.Op, change.Value, issue);
            }

            examples = example is null ? [Page(VoiceView.MyIssues)]
                : change.Value is null ? [Usual(example), Change(ProposalOperation.Sprint, "next", example)]
                : [Change(change.Op, change.Value, example), Opens(example)];
        }
        else if (placeVerb || page is not null)
        {
            suggestion = page is { } view ? Page(view) : null;
            examples = [Page(VoiceView.Settings), Page(VoiceView.MyIssues)];
        }
        else
        {
            examples = example is null ? [Page(VoiceView.MyIssues), Page(VoiceView.Settings)] : [Usual(example), Opens(example)];
        }

        var heardAs = Fold(text).Trim('.', '!', '?', ' ');
        bool Fits(Command c) => Fold(c.Text) != heardAs && c.Means(Read(context with { Utterance = c.Text }));
        var suggested = suggestion is { } s && Fits(s) ? s.Text : null;
        return new VoiceNearMiss(suggested, examples.OfType<Command>()
            .Where(e => e.Text != suggested)
            .DistinctBy(e => e.Text)
            .Where(Fits)
            .Select(e => e.Text)
            .Take(MaxExamples)
            .ToList());

        Command? Change(ProposalOperation op, string value, string key) => ChangePhrase(da, op, value, key) is { } phrase
            ? new Command(phrase, r => r is { Kind: VoiceKind.Operations, Unsure: false }
                && r.Actions.Any(a => a.Operation == op && a.IssueReference == key && a.Value == value))
            : null;
        Command? Page(VoiceView view) => PagePhrase(da, view) is { } phrase
            ? new Command(phrase, r => r is { Kind: VoiceKind.Navigate, Unsure: false } && r.Navigate?.View == view)
            : null;
        Command? Opens(string? key) => key is null ? null
            : new Command(da ? $"åbn {key}" : $"open {key}", r => r is { Kind: VoiceKind.Navigate, Unsure: false } && r.Navigate is { View: VoiceView.Issue } n && n.Issue == key);
        // A change most issues can take: done, or reopened when it is done.
        Command? Usual(string key) => Change(ProposalOperation.State, StateOf(context, key) == "done" ? "todo" : "done", key);
    }

    private static string? StateOf(VoiceContext context, string key) =>
        context.CurrentIssue is { } current && current.Key == key ? current.State : context.Issues.FirstOrDefault(h => h.Key == key)?.State;

    /// <summary>A command to offer, and what it must read as.</summary>
    private sealed record Command(string Text, Func<VoiceReading, bool> Means);

    /// <summary>
    /// The issue a change without one was meant for: the key said, else the title the other words name, else the
    /// issue on screen when no other word was said. Null when it isn't clear.
    /// </summary>
    private static string? Issue(VoiceContext context, Clause clause, string? said, string? fuzzy)
    {
        if (said is not null)
        {
            return said;
        }

        var other = clause.Content.Where(w => w != fuzzy && !Generic.Contains(Fold(w))).ToList();
        if (other.Count == 0)
        {
            return context.CurrentIssue?.Key;
        }

        return MatchTitles(string.Join(' ', other), context.Issues, out var complete) is [var one] && complete ? one : null;
    }

    /// <summary>A state word one letter off (two in a long word), same first letter: "fædig" is færdig. One state only.</summary>
    private static (ProposalOperation Op, string? Value, string? Word) FuzzyState(List<string> words)
    {
        foreach (var raw in words)
        {
            var word = Fold(raw);
            if (word.Length < 5 || Stop.Contains(word) || Known(word))
            {
                continue;
            }

            var states = States.Where(s => s.Words.Length == 1 && Close(word, s.Words[0].TrimEnd('*'))).Select(s => s.Value).Distinct().ToList();
            if (states is [var state])
            {
                return (ProposalOperation.State, state, raw);
            }
        }

        return default;
    }

    /// <summary>A page named one letter off ("indstilinger"); a board or plan only with a project on screen.</summary>
    private static VoiceView? FuzzyPage(List<Token> t, bool[] used, VoiceContext context)
    {
        var views = t.Where((x, i) => !used[i] && !x.IsKey && !x.IsNumber && x.Word.Length >= 5 && !Stop.Contains(x.Word) && !Known(x.Word))
            .SelectMany(x => PageWords.Where(p => Close(x.Word, p.Word) && (context.Project is not null || p.View is not (VoiceView.Board or VoiceView.Plan))))
            .Select(p => p.View).Distinct().ToList();
        return views is [var view] ? view : null;
    }

    /// <summary>A word the reader knows is no misspelling of another: "medlemmer" is not "medlemmerne" a letter off.</summary>
    private static bool Known(string word) =>
        Lexicon.Contains(word) || PageWords.Any(p => p.Word == word)
        || States.Any(s => s.Words.Length == 1 && Matches(word, s.Words[0]))
        || new[] { MemberWords, ImportWords, ImportVerbs, ProjectWords, Here }.Concat(Pages.Select(p => p.Phrases))
            .Any(phrases => phrases.Any(p => p.Length == 1 && Matches(word, p[0])));

    /// <summary>One letter apart (two from 8 letters), starting alike, and not the same word.</summary>
    private static bool Close(string word, string target) =>
        target.Length >= 5 && word != target && word[0] == target[0] && Distance(word, target) <= (target.Length >= 8 ? 2 : 1);

    /// <summary>A change as it is said: verified by reading it back before anyone sees it.</summary>
    private static string? ChangePhrase(bool da, ProposalOperation op, string value, string key) => (op, value) switch
    {
        (ProposalOperation.State, "done") => da ? $"markér {key} som færdig" : $"mark {key} as done",
        (ProposalOperation.State, "inProgress") => da ? $"markér {key} som i gang" : $"mark {key} as in progress",
        (ProposalOperation.State, "inReview") => da ? $"markér {key} som klar til review" : $"mark {key} as ready for review",
        (ProposalOperation.State, "todo") => da ? $"genåbn {key}" : $"reopen {key}",
        (ProposalOperation.State, "backlog") => da ? $"læg {key} i backloggen" : $"move {key} to the backlog",
        (ProposalOperation.State, "canceled") => da ? $"annullér {key}" : $"cancel {key}",
        (ProposalOperation.Sprint, "next") => da ? $"flyt {key} til næste sprint" : $"move {key} to next sprint",
        (ProposalOperation.Sprint, "current") => da ? $"flyt {key} til det nuværende sprint" : $"move {key} to the current sprint",
        (ProposalOperation.Sprint, "none") => da ? $"tag {key} ud af sprintet" : $"take {key} out of the sprint",
        (ProposalOperation.Sprint, _) => da ? $"flyt {key} til {value}" : $"move {key} to {value}",
        (ProposalOperation.Assignee, "me") => da ? $"giv {key} til mig" : $"assign {key} to me",
        (ProposalOperation.Assignee, "none") => da ? $"fjern tildelingen på {key}" : $"unassign {key}",
        (ProposalOperation.Assignee, _) => da ? $"giv {key} til {value}" : $"assign {key} to {value}",
        (ProposalOperation.Estimate, _) => da ? $"estimér {key} til {value} timer" : $"estimate {key} at {value} hours",
        _ => null,
    };

    private static string? PagePhrase(bool da, VoiceView view) => view switch
    {
        VoiceView.Settings => da ? "åbn indstillinger" : "open settings",
        VoiceView.AiSettings => da ? "åbn AI-indstillinger" : "open AI settings",
        VoiceView.Members => da ? "åbn medlemmer" : "open members",
        VoiceView.Imports => da ? "åbn importerne" : "open imports",
        VoiceView.Time => da ? "åbn min tid" : "open my time",
        VoiceView.Board => da ? "vis tavlen" : "show the board",
        VoiceView.Plan => da ? "vis planen" : "show the plan",
        VoiceView.MyIssues => da ? "vis mine opgaver" : "show my issues",
        _ => null,
    };

    /// <summary>Words that name a page, for a near-miss: "indstilinger" is settings.</summary>
    private static readonly (string Word, VoiceView View)[] PageWords =
    [
        ("indstillinger", VoiceView.Settings), ("indstillingerne", VoiceView.Settings), ("settings", VoiceView.Settings),
        ("medlemmer", VoiceView.Members), ("medlemmerne", VoiceView.Members), ("members", VoiceView.Members),
        ("importerne", VoiceView.Imports), ("imports", VoiceView.Imports),
        ("tidsregistrering", VoiceView.Time), ("timesheet", VoiceView.Time), ("timesedlen", VoiceView.Time),
        ("tavlen", VoiceView.Board), ("board", VoiceView.Board),
        ("planen", VoiceView.Plan), ("roadmap", VoiceView.Plan), ("køreplanen", VoiceView.Plan),
    ];
}
