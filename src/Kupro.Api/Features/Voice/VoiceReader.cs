using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Sprints;

namespace Kupro.Api.Features.Voice;

/// <summary>
/// The offline reader (task 048): intent and slots from Danish and English lexicons instead of fixed sentences, so word
/// order, fillers, politeness and Whisper's spelling matter little. Deterministic and fast, and the model path's floor.
/// A question or a negation never changes anything (D4). Its spec is the corpus in <c>tests/Kupro.Tests/Voice/corpus</c>.
/// </summary>
internal static partial class VoiceReader
{
    private const double KeyConfidence = 0.95;
    private const double ScreenConfidence = 0.9;
    private const double TitleConfidence = 0.85;
    private const double PartialConfidence = 0.7;
    private const double WordsConfidence = 0.6;

    private static readonly VoiceReading Nothing = new(VoiceKind.None, [], null, null);

    public static VoiceReading Read(VoiceContext context)
    {
        var projects = context.Projects.Select(ParseProject).ToList();
        var (text, polite) = Opening(context.Utterance);
        // A new title is cut off first: its words are no command and no question ("omdøb KUP-3 til Hvorfor er login langsomt?").
        var rename = Rename(text, context);
        if (text.Length == 0)
        {
            return Nothing;
        }

        var question = !polite && IsQuestion(rename is not null && IsOrder(text[..rename.Index]) ? text[..rename.Index] : text);
        // A new sprint is never a move or a place ("lav et nyt sprint" is not "the sprint"): created, or nothing (D9).
        if (NewSprintCue().Match(text) is { Success: true } sprintCue && !(rename?.Index < sprintCue.Index))
        {
            return question ? Nothing : NewSprint(text, sprintCue, context, projects);
        }

        var negated = false;
        var unsure = false;
        List<ExtractedAction> actions = question ? [] : Changes(text, rename, context, projects, out negated, out unsure);
        if (actions.Count > 0)
        {
            return new VoiceReading(VoiceKind.Operations, actions, null, null, unsure || actions.Any(a => a.Confidence < TitleConfidence));
        }

        // A change that was said and negated is not a place either, nor is talk about a title ("titlen på KUP-3 er dårlig").
        if (!question && (negated || (TitleTalk().Match(text) is { Success: true } talk && !OpensPlace(text[..talk.Index]))))
        {
            return Nothing;
        }

        return Navigation(text, context, projects, question) is ({ } target, var leftover)
            ? new VoiceReading(VoiceKind.Navigate, [], target, null, leftover)
            : Nothing;
    }

    // ---------------------------------------------------------------- changes

    private static List<ExtractedAction> Changes(string text, RenameSaid? rename, VoiceContext context, List<(string Key, string Name)> projects, out bool negated,
        out bool unsure)
    {
        var actions = new List<ExtractedAction>();
        var (head, said) = TextOperation(text, projects);
        // Whichever was said first owns the words after it: a comment may mention a rename, a title may be "Kommentarer …".
        if (rename is not null && (said is null || rename.Index <= head.Length))
        {
            (head, said) = (text[..rename.Index], null);
        }
        else
        {
            rename = null;
        }

        var clauses = Clauses(head, context).Select(c => Analyze(c, context)).ToList();
        negated = clauses.Any(c => c.Negated && c.Ops.Count > 0) || rename is { Negated: true };

        // Keys said apart from any change ("KUP-3, yeah, that's resolved") are what "that" means.
        var floating = clauses.Where(c => c.Ops.Count == 0).SelectMany(c => c.Keys).ToList();
        var changes = clauses.Where(c => c.Ops.Count > 0 && !c.Negated && !c.Navigates).ToList();

        // With a key, words left over are words the reader didn't understand ("let Anna handle KUP-3").
        unsure = (said?.Unsure ?? false) || changes.Any(c => c.Keys.Count > 0 && c.Content.Any(w => !Generic.Contains(Fold(w))));
        string? last = null;
        foreach (var clause in changes)
        {
            if (Reference(clause, last, floating, context) is not { } reference)
            {
                continue;
            }

            foreach (var key in clause.Keys.Count > 1 ? clause.Keys : [reference.Issue])
            {
                foreach (var (op, value) in clause.Ops)
                {
                    actions.Add(new ExtractedAction(op, key, value, key == reference.Issue ? reference.Confidence : KeyConfidence, clause.Text.Trim()));
                }
            }

            if (ProposalValues.IsIssueKey(reference.Issue))
            {
                last = reference.Issue;
            }
        }

        // "Luk KUP-3, KUP-4": keys said on their own go with the one change that names its issue by key.
        if (changes is [{ Keys.Count: > 0 } only] && clauses.Where(c => c.Ops.Count == 0 && c.OnlyKeys).SelectMany(c => c.Keys).ToList() is { Count: > 0 } more)
        {
            foreach (var key in more.Where(k => !only.Keys.Contains(k)))
            {
                actions.AddRange(only.Ops.Select(o => new ExtractedAction(o.Op, key, o.Value, KeyConfidence, only.Text.Trim())));
            }
        }

        if (rename is { Negated: false } && RenamedIssue(rename.Reference, rename.Quoted, last ?? floating.FirstOrDefault(), context) is { } renamed)
        {
            actions.Add(new ExtractedAction(ProposalOperation.Title, renamed.Issue, rename.Title, renamed.Confidence, rename.Snippet));
            unsure |= rename.Unsure;
        }

        if (said is { } textual)
        {
            var issue = textual.Reference switch
            {
                "" when textual.Op == ProposalOperation.Comment => last ?? floating.FirstOrDefault() ?? context.CurrentIssue?.Key,
                _ when textual.Op == ProposalOperation.Comment && IsPronoun(textual.Reference) => last ?? context.CurrentIssue?.Key,
                _ when textual.Op == ProposalOperation.Comment && !ProposalValues.IsIssueKey(textual.Reference.ToUpperInvariant()) =>
                    MatchTitles(textual.Reference, context.Issues, out _) is [var one] ? one : textual.Reference,
                _ => textual.Reference.ToUpperInvariant(),
            };
            if (issue is not null)
            {
                actions.Add(new ExtractedAction(textual.Op, issue, textual.Value, KeyConfidence, textual.Snippet));
            }
        }

        return actions;
    }

    // ---------------------------------------------------------------- renames

    /// <param name="Index">Where the rename starts; what comes before it is read as usual.</param>
    /// <param name="Reference">The issue as said; empty for the one being talked about.</param>
    /// <param name="Unsure">Something was said after a quoted title, and it isn't read.</param>
    /// <param name="Quoted">The issue was named by its old title in quotes: a title, even when it reads "This one".</param>
    private sealed record RenameSaid(int Index, string Reference, string Title, bool Negated, string Snippet, bool Unsure, bool Quoted);

    /// <summary>
    /// "Omdøb X til Y", "change the title of X to Y", "kald X for Y", "X skal hedde Y" (task 057). Y is kept word for word
    /// to the end of the utterance. Null when no new title was said.
    /// </summary>
    private static RenameSaid? Rename(string text, VoiceContext context)
    {
        var found = new List<RenameSaid>();
        if (RenameCue().Match(text) is { Success: true } cue && SplitRename(text[(cue.Index + cue.Length)..], context) is var (reference, title))
        {
            found.Add(Said(cue.Index, reference, title));
        }

        if (CallCue().Match(text) is { Success: true } call && !IsState(call.Groups["title"].Value, context))
        {
            found.Add(Said(call.Index, call.Groups["ref"].Value, call.Groups["title"].Value));
        }

        // "X skal hedde Y" has no verb in front, so X must be an issue here: "barnet skal hedde Ida" is chat.
        if (ShallBeCalled().Match(text) is { Success: true } shall)
        {
            var group = shall.Groups["ref"];
            var start = group.Index + LastClause(group.Value);
            var subject = text[start..(group.Index + group.Length)];
            var said = TitleOf().Replace(subject, "").Trim();
            if (said.Length == 0 || ReferenceKey(said) is not null || PointsAtIssue(said) || TitledIssue(said, context) is { Confidence: >= TitleConfidence })
            {
                found.Add(Said(start, said, shall.Groups["title"].Value));
            }
        }

        return found.Where(r => r.Title.Length > 0).MinBy(r => r.Index);

        RenameSaid Said(int index, string reference, string title)
        {
            var before = Tokenize(text[LastClause(text[..index])..index]);
            var unquoted = ProposalValues.Unquote(reference);
            var quoted = unquoted != reference.Trim();
            // "omdøb ikke KUP-3 til …"; a quoted old title ("Never lose data") is no negation.
            var negated = !quoted && Tokenize(reference) is [var first, ..] && Negations.Contains(first.Word)
                || before.Any(x => Negations.Contains(x.Word)) || Consume(before, new bool[before.Count], NegationPhrases);
            title = ProposalValues.WithoutThanks(title);
            var tail = QuotedTitle().Match(title);
            title = tail.Success ? tail.Groups["title"].Value.Trim() : ProposalValues.Unquote(title.EndsWith("..", StringComparison.Ordinal) ? title : title.TrimEnd('.'));
            return new RenameSaid(index, unquoted, title, negated, text[index..].Trim(), tail.Success, quoted);
        }
    }

    /// <summary>
    /// The rename is an order of its own: nothing before it, another clause, or only "og så". Then a "?" at the end belongs
    /// to the title; after "vi kunne" it makes the whole thing a question.
    /// </summary>
    private static bool IsOrder(string before)
    {
        var t = Tokenize(before[LastClause(before)..]);
        var used = new bool[t.Count];
        Consume(t, used, Fillers);
        return t.Where((x, i) => !used[i]).All(x => x.Word is "og" or "ogsa" or "and" or "then" or "also");
    }

    /// <summary>"Åbn opgaven der hedder …": a place, told by the verb it starts with.</summary>
    private static bool OpensPlace(string before)
    {
        var t = Tokenize(before);
        var used = new bool[t.Count];
        Consume(t, used, Fillers);
        var first = Array.IndexOf(used, false);
        return first >= 0 && Consume(t, used, NavVerbs) && used[first];
    }

    private const int MaxSplits = 8;

    /// <summary>
    /// Both the old and the new title may hold "til/to", so every split is tried: a key or "this one" wins, then a whole
    /// title ("Eksport af issues til CSV"), then the first words that mean one issue.
    /// </summary>
    private static (string Reference, string Title)? SplitRename(string rest, VoiceContext context)
    {
        var splits = RenameTo().Matches(rest).Select(m => (Reference: rest[..m.Index].Trim(' ', ','), Title: rest[(m.Index + m.Length)..]))
            .Where(s => s.Title.Trim().Length > 0).Take(MaxSplits).ToList();
        if (splits.Count == 0)
        {
            return null;
        }

        var first = splits[0].Reference;
        if (first.Length == 0 || ReferenceKey(first) is not null || PointsAtIssue(first))
        {
            return splits[0];
        }

        bool Sure(string reference, double confidence) => TitledIssue(ProposalValues.Unquote(reference), context) is { } issue && issue.Confidence >= confidence;
        return splits.Where(s => Sure(s.Reference, KeyConfidence)).Concat(splits.Where(s => Sure(s.Reference, TitleConfidence))).Append(splits[0]).First();
    }

    /// <summary>The issue a rename is about, or null when none was said and none is on screen.</summary>
    private static Ref? RenamedIssue(string reference, bool quoted, string? last, VoiceContext context)
    {
        if (quoted)
        {
            return TitledIssue(reference, context) ?? new Ref(reference, WordsConfidence);
        }

        if (ReferenceKey(reference) is { } key)
        {
            return new Ref(key, KeyConfidence);
        }

        if (reference.Length == 0 || PointsAtIssue(reference))
        {
            // "This one" is the issue on screen; "it" is the one the earlier change was about.
            return PointsAtScreen(reference) && context.CurrentIssue is { } shown ? new Ref(shown.Key, ScreenConfidence)
                : last is not null ? new Ref(last, KeyConfidence)
                : context.CurrentIssue is { } current ? new Ref(current.Key, ScreenConfidence)
                : null;
        }

        return TitledIssue(reference, context) ?? new Ref(reference, WordsConfidence);
    }

    /// <summary>The one issue whose title this is, whole or in part; null when several or none match.</summary>
    private static Ref? TitledIssue(string reference, VoiceContext context)
    {
        var said = Tokenize(reference).Select(x => x.Word).ToList();
        if (said.Count > 0 && context.Issues.Where(i => Tokenize(i.Title).Select(x => x.Word).SequenceEqual(said)).ToList() is [var whole])
        {
            return new Ref(whole.Key, KeyConfidence);
        }

        return MatchTitles(reference, context.Issues, out var complete) is [var one] ? new Ref(one, complete ? TitleConfidence : PartialConfidence) : null;
    }

    /// <summary>"KUP-3", "opgaven KUP-3": the key, when nothing else names an issue.</summary>
    private static string? ReferenceKey(string reference)
    {
        var t = Tokenize(reference);
        return t.Where(x => x.IsKey).ToList() is [var key] && t.All(x => x.IsKey || Generic.Contains(x.Word) || Stop.Contains(x.Word))
            ? key.Raw.ToUpperInvariant()
            : null;
    }

    /// <summary>"den her", "this one", "opgaven".</summary>
    private static bool PointsAtIssue(string reference) => Tokenize(reference) is { Count: > 0 } t
        && t.All(x => Pronouns.Contains(x.Word) || PronounTails.Contains(x.Word) || Generic.Contains(x.Word));

    /// <summary>"this one", "den her", "denne": the issue on screen, unlike "it" or "den".</summary>
    private static bool PointsAtScreen(string reference) => Tokenize(reference).Any(x => x.Word is "this" or "denne" or "dette" or "her");

    /// <summary>"Call KUP-3 done" closes it.</summary>
    private static bool IsState(string words, VoiceContext context) => Analyze(words, context) is { Ops: [(ProposalOperation.State, _)], Content.Count: 0 };

    /// <summary>Where the last clause of a text starts.</summary>
    private static int LastClause(string text) =>
        Punctuation().Matches(text).Concat(Conjunction().Matches(text)).Select(m => m.Index + m.Length).DefaultIfEmpty(0).Max();

    // ---------------------------------------------------------------- comments and new issues

    /// <param name="Unsure">A project was named that isn't one here ("on the customer portal").</param>
    private sealed record Said(ProposalOperation Op, string Reference, string Value, string Snippet, bool Unsure = false);

    /// <summary>
    /// A comment or a new issue carries its own words, which may hold commas and "og", so it is cut off before clauses
    /// are split. Returns what came before it.
    /// </summary>
    private static (string Head, Said? Said) TextOperation(string text, List<(string Key, string Name)> projects)
    {
        foreach (Match cue in CommentCue().Matches(text))
        {
            var rest = text[(cue.Index + cue.Length)..];
            var head = text[..cue.Index];
            if (CommentOnRef().Match(rest) is { Success: true } on)
            {
                return (head, new Said(ProposalOperation.Comment, on.Groups["ref"].Value.Trim(), Words(on.Groups["text"].Value), text[cue.Index..].Trim()));
            }

            if (CommentHere().Match(rest) is { Success: true } here)
            {
                return (head, new Said(ProposalOperation.Comment, "", Words(here.Groups["text"].Value), text[cue.Index..].Trim()));
            }

            if (CommentOnTitle().Match(rest) is { Success: true } title)
            {
                return (head, new Said(ProposalOperation.Comment, title.Groups["ref"].Value.Trim(), Words(title.Groups["text"].Value), text[cue.Index..].Trim()));
            }
        }

        foreach (Match cue in CreateCue().Matches(text))
        {
            if (CreateRest().Match(text[(cue.Index + cue.Length)..]) is not { Success: true } rest)
            {
                continue;
            }

            var project = rest.Groups["proj"].Success ? MatchProject(Tokenize(rest.Groups["proj"].Value), new bool[99], projects) : null;
            var unknownProject = rest.Groups["proj"].Success && project is null;
            if (unknownProject && CreateRestTitle().Match(text[(cue.Index + cue.Length)..]) is { Success: true } plain)
            {
                rest = plain;
            }
            var title = Words(rest.Groups["text"].Value);
            title = LeadingThat().Replace(title, "");
            if (title.Length > 0)
            {
                title = char.ToUpper(title[0], CultureInfo.InvariantCulture) + title[1..];
                return (text[..cue.Index], new Said(ProposalOperation.CreateIssue, project ?? "", title, text[cue.Index..].Trim(),
                    unknownProject));
            }
        }

        return (text, null);
    }

    private static string Words(string value) => value.Trim().TrimEnd('.', '!', '?', ' ').Trim().Trim('"', '“', '”', '„', '‚', '‘', '’', '\'', '«', '»').Trim();

    /// <summary>
    /// Punctuation always separates; "og/and/then" only where both sides hold a change, so "drag and drop" and
    /// "luk KUP-3 og KUP-4" stay whole.
    /// </summary>
    private static List<string> Clauses(string head, VoiceContext context)
    {
        var clauses = new List<string>();
        foreach (var segment in Punctuation().Split(head).Where(s => s.Trim().Length > 0))
        {
            var cuts = Conjunction().Matches(segment).ToList();
            var start = 0;
            foreach (var cut in cuts)
            {
                var left = segment[start..cut.Index];
                var right = segment[(cut.Index + cut.Length)..];
                if (Analyze(left, context).Ops.Count > 0 && Analyze(right, context).Ops.Count > 0)
                {
                    clauses.Add(left);
                    start = cut.Index + cut.Length;
                }
            }

            clauses.Add(segment[start..]);
        }

        return clauses;
    }

    private sealed record Clause(
        string Text,
        List<(ProposalOperation Op, string Value)> Ops,
        List<string> Keys,
        bool Pronoun,
        List<string> Content,
        bool Negated,
        bool Navigates,
        bool OnlyKeys);

    private static Clause Analyze(string text, VoiceContext context)
    {
        var t = Tokenize(text);
        var used = new bool[t.Count];
        Consume(t, used, Fillers);
        var keys = new List<string>();
        for (var i = 0; i < t.Count; i++)
        {
            if (t[i].IsKey)
            {
                keys.Add(t[i].Raw.ToUpperInvariant());
                used[i] = true;
            }
        }

        string? sprint = null;
        var sprintNone = Consume(t, used, SprintNone);
        if (!sprintNone)
        {
            sprint = NamedSprint(t, used, context.Sprints)
                     ?? (Consume(t, used, SprintNext) ? "next" : Consume(t, used, SprintCurrent) ? "current" : null);
        }

        var sprintWord = sprint is null && !sprintNone && Consume(t, used, SprintWord);
        var person = Person(t, used, context.Members);
        var state = Value(t, used, States);
        var hours = Duration(t, used);
        var estimate = Consume(t, used, EstimateVerbs);
        if (hours is null && estimate)
        {
            hours = BareNumber(t, used);
        }

        // Places and "nobody" first: "take me to the roadmap" is a place, "fjern tildelingen" is nobody.
        var navigates = Consume(t, used, NavVerbs);
        var nobody = Consume(t, used, Nobody);
        var take = Consume(t, used, TakeVerbs);
        var assign = Consume(t, used, AssignVerbs) | take;
        var remove = Consume(t, used, RemoveVerbs);
        var me = Consume(t, used, Me) || (take && t.Any(x => FirstPerson.Contains(x.Word)));
        var move = Consume(t, used, MoveVerbs);
        var negated = t.Where((x, i) => !used[i] && Negations.Contains(x.Word)).Any() || Consume(t, used, NegationPhrases);
        var pronoun = Pronoun(t, used);
        var content = t.Where((x, i) => !used[i] && !Stop.Contains(x.Word) && !x.IsNumber).Select(x => x.Raw).ToList();

        List<(ProposalOperation, string)> ops = [];
        if (sprintNone)
        {
            ops = [(ProposalOperation.Sprint, "none"), (ProposalOperation.State, "backlog")];
        }
        else if (sprint is not null)
        {
            ops = [(ProposalOperation.Sprint, sprint)];
        }
        else if (sprintWord && move)
        {
            ops = [(ProposalOperation.Sprint, "current")];
        }
        else if (hours is not null)
        {
            ops = [(ProposalOperation.Estimate, hours)];
        }
        else if ((nobody || ((assign || remove || move) && (person is not null || me))))
        {
            ops = [(ProposalOperation.Assignee, nobody || remove ? "none" : me && person is null ? "me" : person!)];
        }
        else if (state is not null)
        {
            ops = [(ProposalOperation.State, state)];
        }

        var onlyKeys = keys.Count > 0 && content.Count == 0 && !pronoun;
        return new Clause(text, ops, keys, pronoun, content, negated, navigates, onlyKeys);
    }

    private sealed record Ref(string Issue, double Confidence);

    /// <summary>Which issue a change is about: a key, "it", title words, or the issue on screen. Null when there is none.</summary>
    private static Ref? Reference(Clause clause, string? last, List<string> floating, VoiceContext context)
    {
        if (clause.Keys.Count > 0)
        {
            return new Ref(clause.Keys[0], KeyConfidence);
        }

        var words = clause.Content.Where(w => !Generic.Contains(Fold(w))).ToList();
        if (!clause.Pronoun && words.Count > 0)
        {
            var reference = string.Join(' ', clause.Content);
            return MatchTitles(reference, context.Issues, out var complete) is [var one]
                ? new Ref(one, complete ? TitleConfidence : PartialConfidence)
                : new Ref(reference, WordsConfidence);
        }

        if ((last ?? floating.FirstOrDefault()) is { } said)
        {
            return new Ref(said, KeyConfidence);
        }

        return context.CurrentIssue is { } current ? new Ref(current.Key, ScreenConfidence) : null;
    }

    // ---------------------------------------------------------------- new sprints

    /// <summary>
    /// "Lad os lave et nyt sprint for 2027", "new sprint for KCM starting next Monday" (task 048 D9). Only an opening may
    /// come before the cue, so "vi talte om et nyt sprint" is chat. The value is the first day said, as
    /// YYYY-MM-DD, or "": the service fills in the name, the length and a start that follows the last sprint.
    /// </summary>
    private static VoiceReading NewSprint(string text, Match cue, VoiceContext context, List<(string Key, string Name)> projects)
    {
        var before = Tokenize(text[..cue.Index]);
        var beforeUsed = new bool[before.Count];
        Consume(before, beforeUsed, Fillers);
        // Without a verb the cue opens the sentence: "nyt sprint fra mandag", not "the new sprint starts on Monday".
        var opening = cue.Groups["verb"].Success ? (Func<Token, bool>)(x => Stop.Contains(x.Word)) : _ => false;
        if (before.Where((x, i) => !beforeUsed[i] && !opening(x)).Any() || Tokenize(text).Any(x => Negations.Contains(x.Word)))
        {
            return Nothing;
        }

        var (start, rest) = SprintStart(text[(cue.Index + cue.Length)..], context.Today ?? DateOnly.FromDateTime(DateTime.UtcNow));
        var t = Tokenize(rest);
        var used = new bool[t.Count];
        var project = MatchProject(t, used, projects) ?? "";
        Consume(t, used, Fillers);
        Consume(t, used, SprintLeads);
        var unsure = t.Where((x, i) => !used[i] && !Stop.Contains(x.Word)).Any();
        return new VoiceReading(VoiceKind.Operations,
            [new ExtractedAction(ProposalOperation.CreateSprint, project, start?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                unsure ? PartialConfidence : KeyConfidence, text.Trim())],
            null, null, unsure);
    }

    /// <summary>The first day said after the cue, and the words left. A date without a year that has passed is next year's.</summary>
    private static (DateOnly? Start, string Left) SprintStart(string tail, DateOnly today)
    {
        DateOnly? Upcoming(int month, int day, string year)
        {
            var y = year.Length > 0 ? int.Parse(year, CultureInfo.InvariantCulture) : today.Year;
            if (day < 1 || day > DateTime.DaysInMonth(y, month))
            {
                return null;
            }

            var date = new DateOnly(y, month, day);
            return year.Length == 0 && date < today ? date.AddYears(1) : date;
        }

        string Cut(Match m) => tail.Remove(m.Index, m.Length);

        if (IsoDate().Match(tail) is { Success: true } iso
            && DateOnly.TryParseExact(iso.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var isoDay))
        {
            return (isoDay, Cut(iso));
        }

        if ((DayMonth().Match(tail) is { Success: true } dm ? dm : MonthDay().Match(tail)) is { Success: true } date)
        {
            // A day the month doesn't have ("29. februar" in 2027) is no date: the words stay, so the reading is unsure.
            return Upcoming(Month(date.Groups["m"].Value), int.Parse(date.Groups["d"].Value, CultureInfo.InvariantCulture), date.Groups["y"].Value) is { } exact
                ? (exact, Cut(date))
                : (null, tail);
        }

        if (MonthAlone().Match(tail) is { Success: true } month)
        {
            // Its first Monday. A month without a year is the coming one; this month, once its first Monday has passed, starts next Monday.
            var (m, saidYear) = (Month(month.Groups["m"].Value), month.Groups["y"].Value);
            var first = new DateOnly(saidYear.Length > 0 ? int.Parse(saidYear, CultureInfo.InvariantCulture) : today.Year, m, 1);
            first = saidYear.Length == 0 && m < today.Month ? first.AddYears(1) : first;
            var monday = SprintSeries.FirstMonday(first);
            return (saidYear.Length == 0 && monday < today ? SprintSeries.OnOrAfterMonday(today) : monday, Cut(month));
        }

        if (YearSaid().Match(tail) is { Success: true } year)
        {
            var y = year.Groups["y"].Success ? int.Parse(year.Groups["y"].Value, CultureInfo.InvariantCulture) : today.Year + 1;
            return (SprintSeries.FirstMonday(y), Cut(year));
        }

        if (Weekday().Match(tail) is { Success: true } weekday)
        {
            var wanted = Array.FindIndex(WeekdayNames, n => n.Split('|').Contains(Fold(weekday.Groups["w"].Value))) % 7;
            var ahead = (wanted - (int)today.DayOfWeek + 7) % 7;
            return (today.AddDays(ahead == 0 ? 7 : ahead), Cut(weekday));
        }

        if (NextWeek().Match(tail) is { Success: true } week)
        {
            var ahead = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
            return (today.AddDays(ahead == 0 ? 7 : ahead), Cut(week));
        }

        if (TodayOrTomorrow().Match(tail) is { Success: true } soon)
        {
            return (soon.Groups["tomorrow"].Success ? today.AddDays(1) : today, Cut(soon));
        }

        return (null, tail);
    }

    private static int Month(string said) =>
        Array.FindIndex(MonthNames, n => n.Split('|').Contains(Fold(said).TrimEnd('.'))) + 1;

    /// <summary>Sunday first, as <see cref="DayOfWeek"/>.</summary>
    private static readonly string[] WeekdayNames =
        ["søndag|sunday", "mandag|monday", "tirsdag|tuesday", "onsdag|wednesday", "torsdag|thursday", "fredag|friday", "lørdag|saturday"];

    private static readonly string[] MonthNames =
    [
        "januar|january|jan", "februar|february|feb", "marts|march|mar", "april|apr", "maj|may", "juni|june|jun", "juli|july|jul",
        "august|aug", "september|sept|sep", "oktober|october|okt|oct", "november|nov", "december|dec",
    ];

    // ---------------------------------------------------------------- places

    /// <summary>The place said, and whether words were left that the reader couldn't place.</summary>
    private static (HeardTarget? Target, bool Unsure) Navigation(string text, VoiceContext context, List<(string Key, string Name)> projects,
        bool question)
    {
        if (!question && NewIssueForm(text, projects) is { } form)
        {
            return (form, false);
        }

        if (Page(text, question) is { } page)
        {
            return !question && Titled(text, context.Issues) is { } titled
                ? (new HeardTarget(VoiceView.Issue, titled, "", "", ""), false)
                : (new HeardTarget(page, "", "", "", ""), false);
        }

        var t = Tokenize(text);
        var used = new bool[t.Count];
        (HeardTarget?, bool) Found(HeardTarget target) =>
            (target, t.Where((x, i) => !used[i] && !x.IsKey && !Stop.Contains(x.Word) && !Generic.Contains(x.Word) && !Pronouns.Contains(x.Word)).Any());
        Consume(t, used, Fillers);
        var verb = Consume(t, used, NavVerbs);
        var filter = Consume(t, used, FilterVerbs);
        var key = t.FirstOrDefault(x => x.IsKey)?.Raw.ToUpperInvariant();
        var meaningful = t.Where((x, i) => !used[i] && !Stop.Contains(x.Word)).Count();
        if (!verb && !question && !filter && meaningful > 3)
        {
            return (null, false);
        }

        if (key is not null)
        {
            return Found(new HeardTarget(VoiceView.Issue, key, "", "", ""));
        }

        if (Consume(t, used, MyIssues))
        {
            return Found(new HeardTarget(VoiceView.MyIssues, "", "", "", ""));
        }

        var person = Person(t, used, context.Members) ?? "";
        var project = MatchProject(t, used, projects) ?? SaidProject(t, used) ?? "";
        if (Consume(t, used, SprintNext))
        {
            return Found(new HeardTarget(VoiceView.Sprints, "", project, "", "next"));
        }

        if (Consume(t, used, SprintCurrent))
        {
            return Found(new HeardTarget(VoiceView.Sprints, "", project, "", "current"));
        }

        if (Consume(t, used, SprintWord))
        {
            return Found(new HeardTarget(VoiceView.Sprints, "", project, "", ""));
        }

        if (Consume(t, used, BoardWords))
        {
            return Found(new HeardTarget(VoiceView.Board, "", project, person, ""));
        }

        if (Consume(t, used, PlanWords))
        {
            return Found(new HeardTarget(VoiceView.Plan, "", project, "", ""));
        }

        var list = Consume(t, used, ListWords);
        if (person.Length > 0 && (list || filter))
        {
            return Found(new HeardTarget(VoiceView.List, "", project, person, ""));
        }

        if ((verb || filter) && (project.Length > 0 || list))
        {
            return Found(new HeardTarget(VoiceView.List, "", project, "", ""));
        }

        if (verb && Pronoun(t, used) && context.CurrentIssue is { } current)
        {
            return Found(new HeardTarget(VoiceView.Issue, current.Key, "", "", ""));
        }

        // "The issue called X": "called" is no word of X. Last, it is one: "open Title" finds the issue titled "Title".
        var left = t.Where((x, i) => !used[i] && !Stop.Contains(x.Word)).ToList();
        var words = left.Where((x, i) => i == left.Count - 1
            || x.Word is not ("hedder" or "titlen" or "title" or "called" or "named" or "titled")).Select(x => x.Raw).ToList();
        return verb && words.Count > 0 && MatchTitles(string.Join(' ', words), context.Issues, out var complete) is [var one] && complete
            ? (new HeardTarget(VoiceView.Issue, one, "", "", ""), false)
            : (null, false);
    }

    /// <summary>
    /// "Ny opgave", "opret en opgave i kundeportalen", "open the new issue form": a new issue without a title opens the
    /// form. Only a verb, filler or project may be said around it.
    /// </summary>
    private static HeardTarget? NewIssueForm(string text, List<(string Key, string Name)> projects)
    {
        if (NewIssueCue().Match(text) is not { Success: true } cue)
        {
            return null;
        }

        var before = Tokenize(text[..cue.Index]);
        var beforeUsed = new bool[before.Count];
        Consume(before, beforeUsed, Fillers);
        Consume(before, beforeUsed, NavVerbs);
        var after = Tokenize(text[(cue.Index + cue.Length)..]);
        var afterUsed = new bool[after.Count];
        var project = MatchProject(after, afterUsed, projects) ?? "";
        Consume(after, afterUsed, Fillers);
        bool Left(List<Token> t, bool[] used) => t.Where((x, i) => !used[i] && !Stop.Contains(x.Word) && !Generic.Contains(x.Word)).Any();
        return Left(before, beforeUsed) || Left(after, afterUsed) ? null : new HeardTarget(VoiceView.NewIssue, "", project, "", "");
    }

    /// <summary>
    /// A page that is no issue, board, sprint or plan (task 048 D7): named ("åbn indstillingerne"), or by what is done there
    /// ("importér et projekt", "how do I invite someone?"). Every word must be accounted for, so an issue's title
    /// ("Oversæt indstillinger til dansk") and chat are left alone.
    /// </summary>
    private static VoiceView? Page(string text, bool question)
    {
        var t = Tokenize(text);
        if (t.Any(x => x.IsKey))
        {
            return null;
        }

        var used = new bool[t.Count];
        Consume(t, used, Fillers);
        var asked = Consume(t, used, HowTo) | Consume(t, used, Wishes) | Consume(t, used, NavVerbs);
        // "Vi har medlemmer" is chat; "medlemmer" and "et nyt projekt" on their own are the page.
        var first = Array.IndexOf(used, false);
        while (first >= 0 && first < t.Count && (used[first] || Articles.Contains(t[first].Word)))
        {
            first++;
        }

        // "How do I import?" is the wizard; "where are the imports?" and "how do I find the imports?" are the list.
        var how = t.FindIndex(x => x.Word is "hvordan" or "how");
        var view = Place(t, used, how: how >= 0 && !t.Skip(how + 1).Any(x => Looking.Contains(x.Word)));
        Consume(t, used, Here);
        // Nothing asked: a verb makes it a remark ("the members are here"), not the page's name.
        var named = first >= 0 && first < t.Count && used[first] && !t.Where((x, i) => !used[i]).Any(x => Remarks.Contains(x.Word));
        return view is not null && (asked || question || named) && t.Where((x, i) => !used[i]).All(x => Stop.Contains(x.Word))
            ? view
            : null;
    }

    /// <summary>
    /// The one issue titled exactly what was asked to open: "åbn indstillinger" is the issue "Indstillinger" when there is
    /// one. "Åbn indstillingerne" and "indstillinger" are still the page.
    /// </summary>
    private static string? Titled(string text, IReadOnlyList<IssueHint> hints)
    {
        var t = Tokenize(text);
        var keys = hints.Where(h => IsSaid(Tokenize(h.Title))).Select(h => h.Key).Take(2).ToList();
        return keys is [var one] ? one : null;

        bool IsSaid(List<Token> title)
        {
            for (var at = 1; title.Count > 0 && at + title.Count <= t.Count; at++)
            {
                if (t.Skip(at).Take(title.Count).Select(x => x.Word).SequenceEqual(title.Select(x => x.Word))
                    && Only(t[..at], NavVerbs) && (at + title.Count == t.Count || Only(t[(at + title.Count)..], Fillers)))
                {
                    return true;
                }
            }

            return false;
        }

        // Nothing but fillers and these phrases, one of them at least.
        static bool Only(List<Token> words, string[][] phrases)
        {
            var used = new bool[words.Count];
            var any = Consume(words, used, phrases);
            Consume(words, used, Fillers);
            return any && used.All(u => u);
        }
    }

    private static VoiceView? Place(List<Token> t, bool[] used, bool how)
    {
        foreach (var (phrases, view) in Pages)
        {
            if (Consume(t, used, phrases))
            {
                return view;
            }
        }

        if (Consume(t, used, ProjectWords))
        {
            // "Importér projekt" before "nyt projekt": "importér et nyt projekt" is an import.
            return Consume(t, used, ImportVerbs) | Consume(t, used, ImportWords) ? Importing()
                : Consume(t, used, CreateVerbs) | Consume(t, used, NewWords) ? VoiceView.NewProject
                : null;
        }

        // "Importer" is both "import it" and "the imports": with something to import, or asked how, it is the wizard.
        var verb = Consume(t, used, ImportVerbs);
        if (verb || Consume(t, used, ImportWords))
        {
            var what = Consume(t, used, ImportObjects) | Consume(t, used, CreateVerbs) | Consume(t, used, NewWords);
            return verb || what || how ? Importing() : VoiceView.Imports;
        }

        if (Consume(t, used, MemberWords))
        {
            // "Add someone", "opret en bruger" and "a new member" are done on the page itself.
            _ = Consume(t, used, CreateVerbs) | Consume(t, used, InviteVerbs) | Consume(t, used, NewWords);
            return VoiceView.Members;
        }

        if (Consume(t, used, InviteVerbs) || (Consume(t, used, CreateVerbs) && Consume(t, used, Someone)))
        {
            Consume(t, used, Someone);
            return VoiceView.Members;
        }

        return null;

        VoiceView Importing()
        {
            _ = Consume(t, used, ImportObjects) | Consume(t, used, CreateVerbs) | Consume(t, used, NewWords);
            return VoiceView.NewImport;
        }
    }

    /// <summary>"project Foo" that is no project here: kept as said, so the place is not found rather than guessed.</summary>
    private static string? SaidProject(List<Token> t, bool[] used)
    {
        var at = t.FindIndex(x => x.Word.StartsWith("project", StringComparison.Ordinal) || x.Word.StartsWith("projekt", StringComparison.Ordinal));
        var words = at < 0 ? [] : t.Skip(at + 1).TakeWhile((x, i) => !used[at + 1 + i] && !Stop.Contains(x.Word)).Select(x => x.Raw).ToList();
        return words.Count > 0 ? string.Join(' ', words) : null;
    }

    // ---------------------------------------------------------------- issue titles

    /// <summary>
    /// The hints whose titles share the most words with a reference, Danish endings and compounds split ("login-fejlen"
    /// finds "Login fejler i Safari"). Several equally good matches come back as candidates; none matched is empty.
    /// <paramref name="complete"/>: one issue matched every word that names something.
    /// </summary>
    public static IReadOnlyList<string> MatchTitles(string reference, IReadOnlyList<IssueHint> hints, out bool complete)
    {
        complete = false;
        var said = Tokenize(reference).SelectMany(x => x.Word.Split('-'))
            .Where(w => w.Length > 1 && !Stop.Contains(w) && !Pronouns.Contains(w)).Select(Stem).Distinct().ToList();
        if (said.Count == 0)
        {
            return [];
        }

        var scored = hints.Select(h =>
            {
                var title = Tokenize(h.Title).SelectMany(x => x.Word.Split('-')).Select(Stem).ToList();
                return (h.Key, Matched: said.Where(s => title.Any(w => SameWord(s, w))).ToList());
            })
            .Where(x => x.Matched.Count > 0).ToList();
        if (scored.Count == 0)
        {
            return [];
        }

        var best = scored.Max(x => x.Matched.Count);
        var winners = scored.Where(x => x.Matched.Count == best).OrderBy(x => x.Key, StringComparer.Ordinal).ToList();
        complete = winners.Count == 1 && said.Where(s => !GenericStems.Contains(s)).All(winners[0].Matched.Contains);
        return winners.Take(ProposalValues.MaxCandidates).Select(x => x.Key).ToList();
    }

    private static bool SameWord(string a, string b) =>
        a == b
        || (Math.Min(a.Length, b.Length) >= 4 && (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal)))
        || (Math.Min(a.Length, b.Length) >= 5 && a[0] == b[0] && Distance(a, b) <= 1);

    /// <summary>Danish and English endings off: "fejlen", "fejler" and "fejl" are one word.</summary>
    private static string Stem(string word)
    {
        foreach (var ending in Endings)
        {
            if (word.Length - ending.Length >= 3 && word.EndsWith(ending, StringComparison.Ordinal))
            {
                return word[..^ending.Length];
            }
        }

        return word;
    }

    private static readonly string[] Endings = ["erne", "ernes", "ene", "ens", "ets", "'s", "er", "en", "et", "es", "e", "s"];

    // ---------------------------------------------------------------- people, sprints, durations

    /// <summary>A member's full name, or the said first name when several share it (so nothing is guessed).</summary>
    private static string? Person(List<Token> t, bool[] used, IReadOnlyList<string> members)
    {
        var people = members.Select(m => (Name: m, Full: Fold(m), First: Fold(m.Split(' ')[0]), Last: m.Contains(' ') ? Fold(m[(m.LastIndexOf(' ') + 1)..]) : null)).ToList();
        for (var i = 0; i < t.Count; i++)
        {
            if (used[i] || t[i].IsKey || t[i].IsNumber)
            {
                continue;
            }

            if (i + 1 < t.Count && !used[i + 1])
            {
                var pair = $"{t[i].Word} {Genitive(t[i + 1].Word)}";
                var joined = $"{t[i].Word}-{Genitive(t[i + 1].Word)}";
                var two = people.Where(p => p.Full == pair || p.First == joined).ToList();
                if (two.Count > 0)
                {
                    used[i] = used[i + 1] = true;
                    return Single(two, t[i].Raw + "-" + t[i + 1].Raw);
                }
            }

            var word = t[i].Word;
            if (Stop.Contains(word) || Lexicon.Contains(word))
            {
                continue;
            }

            var named = people.Where(p => p.First == word || p.First == Genitive(word) || p.Last == word || p.Last == Genitive(word)).ToList();
            if (named.Count == 0 && word.Length >= 4)
            {
                named = people.Where(p => p.First[0] == word[0] && (Distance(p.First, word) <= 1 || Distance(p.First, Genitive(word)) <= 1)).ToList();
            }

            if (named.Count > 0)
            {
                used[i] = true;
                return Single(named, Genitive(t[i].Raw));
            }
        }

        return null;

        static string Single(List<(string Name, string Full, string First, string? Last)> found, string said) =>
            found.Count == 1 ? found[0].Name : said;
    }

    /// <summary>"Sørens" and "Søren's" are Søren.</summary>
    private static string Genitive(string word) =>
        word.EndsWith("'s", StringComparison.Ordinal) ? word[..^2]
        : word.Length > 3 && word.EndsWith('s') ? word[..^1]
        : word;

    private static string? NamedSprint(List<Token> t, bool[] used, IReadOnlyList<string> sprints)
    {
        foreach (var sprint in sprints)
        {
            var words = Tokenize(sprint).Select(x => x.Word).ToArray();
            if (words.Length > 0 && Find(t, used, words) is { } at)
            {
                Mark(used, at, words.Length);
                return sprint;
            }
        }

        for (var i = 0; i + 1 < t.Count; i++)
        {
            if (!used[i] && t[i].Word.StartsWith("sprint", StringComparison.Ordinal) && t[i + 1].IsNumber && !used[i + 1])
            {
                used[i] = used[i + 1] = true;
                return $"Sprint {t[i + 1].Raw}";
            }
        }

        return null;
    }

    /// <summary>"tre timer", "en halv dag", "two days", "1,5 t", "3h" as hours, or null.</summary>
    private static string? Duration(List<Token> t, bool[] used)
    {
        for (var u = 0; u < t.Count; u++)
        {
            if (used[u])
            {
                continue;
            }

            if (t[u].IsNumber && UnitSuffix().Match(t[u].Word) is { Success: true } packed
                && Number(packed.Groups["n"].Value) is { } n0 && Units.TryGetValue(packed.Groups["u"].Value, out var f0))
            {
                used[u] = true;
                return Hours(n0 * f0);
            }

            if (!Units.TryGetValue(t[u].Word, out var factor) || u == 0)
            {
                continue;
            }

            decimal? n = null;
            var from = u - 1;
            var prev = t[u - 1].Word;
            if (prev is "halv" or "half" or "halve")
            {
                n = 0.5m;
                if (u >= 4 && t[u - 2].Word is "en" or "a" && t[u - 3].Word is "og" or "and" && Number(t[u - 4].Word) is { } whole)
                {
                    n = whole + 0.5m;
                    from = u - 4;
                }
                else if (u >= 2 && t[u - 2].Word is "en" or "et" or "a")
                {
                    from = u - 2;
                }
            }
            else if (prev is "a" or "an" && u >= 2 && t[u - 2].Word is "half")
            {
                n = 0.5m;
                from = u - 2;
            }
            else if (prev is "of" && u >= 2 && t[u - 2].Word is "couple")
            {
                n = 2;
                from = u >= 3 && t[u - 3].Word is "a" ? u - 3 : u - 2;
            }
            else if (prev is "par")
            {
                n = 2;
                from = u >= 2 && t[u - 2].Word is "et" ? u - 2 : u - 1;
            }
            else if (prev is "halvanden")
            {
                n = 1.5m;
            }
            else if (prev is "en" or "et" or "a" or "an" or "one" or "én")
            {
                n = 1;
            }
            else
            {
                n = Number(prev);
            }

            if (n is null)
            {
                continue;
            }

            Mark(used, from, u - from + 1);
            return Hours(n.Value * factor);
        }

        return null;
    }

    private static string? BareNumber(List<Token> t, bool[] used)
    {
        for (var i = 0; i < t.Count; i++)
        {
            if (!used[i] && Number(t[i].Word) is { } n && (t[i].IsNumber || NumberWords.ContainsKey(t[i].Word)) && t[i].Word is not ("en" or "et" or "a" or "an"))
            {
                used[i] = true;
                return Hours(n);
            }
        }

        return null;
    }

    private static string Hours(decimal hours) => Math.Round(hours, 2).ToString("0.##", CultureInfo.InvariantCulture);

    private static decimal? Number(string word) =>
        decimal.TryParse(word.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? n
        : NumberWords.TryGetValue(word, out var w) ? w
        : null;

    // ---------------------------------------------------------------- spoken keys

    /// <summary>
    /// Keys as Whisper writes them: "kup tolv", "K U P 12", "kup-12", "kcm fire" become KUP-12 and KCM-4; so do keys
    /// it heard as a sound-alike with digits ("kub 12", "cup 33", "Q12"), and with <paramref name="here"/> (the
    /// project on screen, or the only one) "opgave 12", "task 12" and "issue 12". Only the workspace's own project keys
    /// are touched. Best effort: a pass that times out leaves the text as it was.
    /// </summary>
    public static string NormalizeKeys(string text, IEnumerable<string> projectKeys, string? here = null)
    {
        var keys = projectKeys.Where(k => k.Length > 0).ToList();
        foreach (var key in keys)
        {
            var letters = string.Join(@"[\s.\-]*", key.Select(c => Regex.Escape(c.ToString())));
            // A two-letter key ("IT") only takes digits: "it to" is not IT-2.
            var number = key.Length >= 3 ? $@"\d+|{SpokenNumbers}" : @"\d+";
            var pattern = $@"(?<![\p{{L}}\d]){letters}(?:[\s.\-]*|\s+(?:nummer|number|nr\.?|no\.?)\s*)(?<n>{number})(?![\p{{L}}\d])";
            text = Replace(text, () => Regex.Replace(text, pattern, m => $"{key}-{KeyNumber(m)}", Options, TimeSpan.FromMilliseconds(100)));
        }

        // Sound-alikes: only a key of three letters or more, and only when one key sounds like the word.
        var sounds = keys.Where(k => k.Length >= 3).Select(k => (Key: k, Sound: Sound(k))).ToList();
        text = Replace(text, () => SoundAlikeKey.Replace(text, m =>
            sounds.Where(k => SoundsLike(m.Groups["w"].Value, k.Sound, int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture))).ToList() is [var only]
                ? $"{only.Key}-{m.Groups["n"].Value}"
                : m.Value));

        return here is null ? text : Replace(text, () => IssueNoun.Replace(text, m => $"{here}-{KeyNumber(m)}"));

        // Under load the 100 ms budget can run out on short input; the reader then gets that pass's input as it was.
        static string Replace(string text, Func<string> replace)
        {
            try
            {
                return replace();
            }
            catch (RegexMatchTimeoutException)
            {
                return text;
            }
        }
    }

    private static int KeyNumber(Match m) => (int)(Number(m.Groups["n"].Value.ToLowerInvariant().Replace(' ', '-')) ?? 0);

    /// <summary>
    /// Whether a heard word sounds like a key: "kub", "cup" and "KUB" sound like KUP (Danish b/p, c/k and o/u blur).
    /// "Q" is "ku", KUP with its last stop swallowed; not for Q1 to Q4, which are quarters.
    /// </summary>
    private static bool SoundsLike(string word, string keySound, int number)
    {
        var sound = Sound(word);
        return sound == keySound
               || (number > 4 && word.Contains('q', StringComparison.OrdinalIgnoreCase) && keySound.Length > 2
                   && keySound[^1] is 'p' or 't' or 'k' && sound == keySound[..^1]);
    }

    private static string Sound(string word)
    {
        var s = word.ToLowerInvariant().Replace("ph", "f", StringComparison.Ordinal).Replace("ck", "k", StringComparison.Ordinal)
            .Replace("x", "ks", StringComparison.Ordinal).Replace("q", "ku", StringComparison.Ordinal);
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            var folded = c switch
            {
                'c' or 'g' => 'k',
                'b' => 'p',
                'd' => 't',
                'w' => 'v',
                'z' => 's',
                'o' or 'å' => 'u',
                _ => c,
            };
            if (sb.Length == 0 || sb[^1] != folded)
            {
                sb.Append(folded);
            }
        }

        return sb.ToString();
    }

    // ---------------------------------------------------------------- questions and openings

    /// <summary>Fillers and a polite opening off. "Kan du lige …?" is a request, not a question.</summary>
    private static (string Text, bool Polite) Opening(string utterance)
    {
        var text = Fillers0().Replace(utterance.Trim(), "");
        var polite = Polite().Match(text);
        if (!polite.Success)
        {
            return (text.Trim(), false);
        }

        text = text[polite.Length..].Trim().TrimEnd('?', ' ');
        return (PoliteEnd().Replace(text, "").Trim(), true);
    }

    /// <summary>Ends in "?" or starts like one ("er", "should"), but "Do not …" is an order.</summary>
    private static bool IsQuestion(string text) =>
        text.TrimEnd().EndsWith('?')
        || (Tokenize(text) is [var first, .. var rest] && QuestionWords.Contains(first.Word) && !(rest is [var second, ..] && Negations.Contains(second.Word)));

    private static bool IsPronoun(string reference) => Tokenize(reference).All(x => Pronouns.Contains(x.Word) || Generic.Contains(x.Word));

    /// <summary>"it", "den her", "this one": a pronoun, unless words that name something follow ("den mørke tilstand").</summary>
    private static bool Pronoun(List<Token> t, bool[] used)
    {
        for (var i = 0; i < t.Count; i++)
        {
            if (used[i] || !Pronouns.Contains(t[i].Word))
            {
                continue;
            }

            var next = i + 1;
            while (next < t.Count && !used[next] && (PronounTails.Contains(t[next].Word) || Generic.Contains(t[next].Word)))
            {
                next++;
            }

            var named = next < t.Count && !used[next] && !Stop.Contains(t[next].Word) && !t[next].IsKey && !t[next].IsNumber && !Pronouns.Contains(t[next].Word);
            if (t[i].Word is "den" or "det" or "the" && named)
            {
                continue;
            }

            // "the" alone is an article ("the next sprint"); only "the issue", "the one" point at something.
            if (t[i].Word == "the" && next == i + 1)
            {
                continue;
            }

            Mark(used, i, next - i);
            return true;
        }

        return false;
    }

    // ---------------------------------------------------------------- projects

    private static (string Key, string Name) ParseProject(string project) =>
        project.IndexOf(':') is var colon and > 0 ? (project[..colon].Trim(), project[(colon + 1)..].Trim()) : (project.Trim(), project.Trim());

    /// <summary>A project said by key ("KCM", "KCM's") or name ("kundeportalen"), as its key.</summary>
    private static string? MatchProject(List<Token> t, bool[] used, List<(string Key, string Name)> projects)
    {
        for (var i = 0; i < t.Count; i++)
        {
            if (used.Length > i && used[i])
            {
                continue;
            }

            foreach (var (key, name) in projects)
            {
                var k = key.ToLowerInvariant();
                if (t[i].Word == k || Genitive(t[i].Word) == k)
                {
                    Mark(used, i, 1);
                    return key;
                }

                var words = Tokenize(name).Select(x => Stem(x.Word)).ToArray();
                if (words.Length > 0 && i + words.Length <= t.Count && words.Select((w, j) => Stem(Genitive(t[i + j].Word)) == w).All(x => x))
                {
                    Mark(used, i, words.Length);
                    return key;
                }
            }
        }

        return null;
    }

    // ---------------------------------------------------------------- tokens and lexicons

    private sealed record Token(string Raw, string Word, bool IsKey, bool IsNumber);

    private static List<Token> Tokenize(string text) =>
        TokenPattern().Matches(text).Select(m => new Token(m.Value, Fold(m.Value), m.Groups["key"].Success, m.Groups["num"].Success)).ToList();

    /// <summary>Lower case, accents off ("markér" is "marker"), for matching only. æ and ø stay; å becomes a.</summary>
    internal static string Fold(string s)
    {
        var decomposed = s.ToLowerInvariant().Replace('’', '\'').Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(c);
            }
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Phrases as folded words; a word ending in <c>*</c> matches any word it starts.</summary>
    private static string[][] Phrases(params string[] phrases) =>
        phrases.Select(p => p.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Fold).ToArray()).OrderByDescending(p => p.Length).ToArray();

    private static (string[] Words, string Value)[] Valued(params (string Phrase, string Value)[] entries) =>
        entries.Select(e => (e.Phrase.Split(' ').Select(Fold).ToArray(), e.Value)).OrderByDescending(e => e.Item1.Length).ToArray();

    private static bool Matches(string word, string pattern) =>
        pattern.EndsWith('*') ? word.StartsWith(pattern[..^1], StringComparison.Ordinal) : word == pattern;

    private static int? Find(List<Token> t, bool[] used, string[] phrase)
    {
        for (var i = 0; i + phrase.Length <= t.Count; i++)
        {
            var hit = true;
            for (var j = 0; j < phrase.Length && hit; j++)
            {
                hit = !used[i + j] && !t[i + j].IsKey && Matches(t[i + j].Word, phrase[j]);
            }

            if (hit)
            {
                return i;
            }
        }

        return null;
    }

    private static bool Consume(List<Token> t, bool[] used, string[][] phrases)
    {
        var any = false;
        foreach (var phrase in phrases)
        {
            while (Find(t, used, phrase) is { } at)
            {
                Mark(used, at, phrase.Length);
                any = true;
            }
        }

        return any;
    }

    private static string? Value(List<Token> t, bool[] used, (string[] Words, string Value)[] entries)
    {
        foreach (var (words, value) in entries)
        {
            if (Find(t, used, words) is { } at)
            {
                Mark(used, at, words.Length);
                return value;
            }
        }

        return null;
    }

    private static void Mark(bool[] used, int from, int count)
    {
        for (var i = from; i < from + count && i < used.Length; i++)
        {
            used[i] = true;
        }
    }

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var above = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }

        return row[b.Length];
    }

    private static readonly string[][] Fillers = Phrases(
        "øh", "øhm", "øhh", "æh", "æhm", "hmm", "hm", "um", "umm", "uh", "uhm", "okay", "ok", "altså", "ja", "jo", "yeah", "yes",
        "yep", "nå", "well", "hey", "hej", "please", "venligst", "tak", "thanks", "thank you", "lige", "bare", "just", "nu", "now",
        "kan du", "kunne du", "vil du", "gider du", "can you", "could you", "would you", "will you", "godt", "så", "so",
        "sgu", "jo", "faktisk", "actually", "cirka", "ca", "omkring", "about", "around", "roughly", "approximately", "maybe", "måske",
        "call it a day");

    private static readonly (string[] Words, string Value)[] States = Valued(
        ("færdig*", "done"), ("luk", "done"), ("lukke", "done"), ("lukker", "done"), ("lukket", "done"), ("lukkes", "done"),
        ("afslut*", "done"), ("løst", "done"), ("fikset", "done"), ("fixet", "done"), ("fixed", "done"), ("klaret", "done"),
        ("ordnet", "done"), ("fuldført", "done"), ("fuldfør", "done"), ("done", "done"), ("finished", "done"), ("finish", "done"),
        ("complete", "done"), ("completed", "done"), ("closed", "done"), ("close", "done"), ("resolved", "done"), ("resolve", "done"),
        ("shipped", "done"), ("wrapped up", "done"), ("wrap up", "done"),
        ("i gang", "inProgress"), ("igang", "inProgress"), ("in progress", "inProgress"), ("in-progress", "inProgress"),
        ("started", "inProgress"), ("start", "inProgress"), ("starte", "inProgress"), ("starter", "inProgress"), ("startet", "inProgress"),
        ("begynd", "inProgress"), ("begynde", "inProgress"), ("begynder", "inProgress"), ("begyndt", "inProgress"),
        ("working on", "inProgress"), ("work on", "inProgress"), ("arbejder på", "inProgress"), ("arbejde på", "inProgress"),
        ("arbejd på", "inProgress"), ("sidder med", "inProgress"), ("kick off", "inProgress"), ("kicked off", "inProgress"),
        ("under arbejde", "inProgress"), ("doing", "inProgress"), ("tager fat i", "inProgress"), ("tag fat i", "inProgress"),
        ("til review", "inReview"), ("i review", "inReview"), ("in review", "inReview"), ("ready for review", "inReview"),
        ("klar til review", "inReview"), ("klar til gennemgang", "inReview"), ("til gennemgang", "inReview"), ("code review", "inReview"),
        ("review", "inReview"), ("reviewe", "inReview"), ("klar", "inReview"), ("ready", "inReview"), ("gennemgang", "inReview"),
        ("todo", "todo"), ("to do", "todo"), ("to-do", "todo"), ("genåbn*", "todo"), ("genåben", "todo"), ("åbn igen", "todo"),
        ("åben igen", "todo"), ("reopen*", "todo"), ("re-open*", "todo"), ("open again", "todo"),
        ("backlog*", "backlog"),
        ("annuller*", "canceled"), ("aflys*", "canceled"), ("drop", "canceled"), ("droppe", "canceled"), ("dropper", "canceled"),
        ("droppet", "canceled"), ("dropped", "canceled"), ("cancel*", "canceled"), ("skrot*", "canceled"), ("kassér", "canceled"),
        ("kasseret", "canceled"), ("won't do", "canceled"), ("wont do", "canceled"), ("wontfix", "canceled"));

    private static readonly string[][] SprintNone = Phrases(
        "ud af sprint*", "ud af det sprint", "ud af det nuværende sprint", "ud af det her sprint", "fra sprint*", "out of the sprint",
        "out of this sprint", "out of the current sprint", "out of sprint", "from the sprint", "from this sprint", "off the sprint",
        "from the current sprint", "ingen sprint", "no sprint", "uden sprint");

    private static readonly string[][] SprintNext = Phrases(
        "næste sprint*", "kommende sprint*", "next sprint", "upcoming sprint", "following sprint", "sprintet efter", "the sprint after");

    private static readonly string[][] SprintCurrent = Phrases(
        "nuværende sprint*", "dette sprint", "det her sprint", "denne sprint", "aktive sprint*", "igangværende sprint*",
        "current sprint", "this sprint", "active sprint", "present sprint", "ongoing sprint", "det sprint vi er i", "sprintet vi er i");

    private static readonly string[][] SprintWord = Phrases("sprint*");

    private static readonly string[][] EstimateVerbs = Phrases(
        "estimér", "estimer", "estimere", "estimerer", "estimat*", "size", "sized", "vurder", "vurderer");

    private static readonly string[][] TakeVerbs = Phrases(
        "tag", "tage", "tager", "take", "takes", "taking", "took", "overtag*", "take over", "takes over", "picks up", "pick up");

    private static readonly string[][] AssignVerbs = Phrases(
        "giv", "give", "giver", "gives", "giving", "tildel*", "assign", "assigns", "assigned", "reassign*", "overdrag*", "hand", "hand over",
        "pass", "uddeleger", "delegér", "delegate");

    private static readonly string[][] RemoveVerbs = Phrases("fjern", "fjerne", "remove", "off");

    private static readonly string[][] Nobody = Phrases(
        "ingen", "nobody", "no one", "noone", "unassign*", "fjern tildeling*", "fjern ansvarlig*", "uden ansvarlig", "ikke tildelt", "not assigned");

    private static readonly string[][] Me = Phrases("mig", "me", "myself", "selv", "mig selv");

    private static readonly HashSet<string> FirstPerson = ["jeg", "i", "i'll", "i'm", "ill", "im"];

    /// <summary>Only words that never name a thing: "push" and "plan" are often title words.</summary>
    private static readonly string[][] MoveVerbs = Phrases(
        "flyt", "flytte", "flytter", "ryk", "rykke", "rykker", "skub", "skubbe", "put", "move", "add", "tilføj", "læg", "smid",
        "sæt", "sætte", "set", "mark", "markér", "markere", "marker", "planlæg", "skift", "ændr");

    private static readonly string[][] NavVerbs = Phrases(
        "åbn", "åben", "vis", "vise", "vis mig", "vise mig", "gå til", "navigér til", "naviger til", "navigeret til", "navigerer til", "navigér", "naviger", "slå op", "hop til",
        "show", "show me", "open", "go to", "take me to", "navigate to", "bring up", "pull up", "jump to", "view", "se", "lad mig se",
        "find");

    private static readonly string[][] FilterVerbs = Phrases("filtrer", "filtrér", "filter", "filter by", "filtrer på", "filtrer efter", "kun");

    private static readonly string[][] MyIssues = Phrases(
        "mine opgaver", "mine sager", "mine issues", "mit arbejde", "mine ting", "my issues", "my tasks", "my work", "my tickets",
        "hvad har jeg af opgaver", "hvad skal jeg lave", "what's on my plate", "what am i working on", "what should i work on",
        "assigned to me", "tildelt mig", "hvad har jeg");

    private static readonly string[][] BoardWords = Phrases("board*", "tavle", "tavlen", "kanban*");

    private static readonly string[][] PlanWords = Phrases(
        "plan", "planen", "roadmap*", "køreplan*", "leveranceplan*", "delivery plan", "tidslinje*", "timeline", "gantt");

    private static readonly string[][] ListWords = Phrases(
        "liste", "listen", "list", "issue list", "issues", "opgaver", "opgaverne", "sager", "sagerne", "oversigt*", "backlog*", "tasks", "tickets");

    /// <summary>Pages with a name of their own, the longer names first: "AI settings" before "settings".</summary>
    private static readonly (string[][] Phrases, VoiceView View)[] Pages =
    [
        (Phrases("ai-indstilling*", "ai indstilling*", "ai-settings", "ai settings", "ai-timer", "ai timer", "ai hours", "ai-nøgle*", "ai nøgle*",
            "ai key", "indstilling* for ai", "indstilling* til ai", "settings for ai"), VoiceView.AiSettings),
        (Phrases("teamets tid", "teamets timer", "teamets tidsregistrering*", "holdets tid", "holdets timer", "alles tid", "alles timer", "teamtid",
            "team time", "team-time", "team hours", "team's time", "team's hours", "everyone's time", "everyone's hours", "everybody's time"), VoiceView.TeamTime),
        (Phrases("tidsregistrering*", "min tid", "mine timer", "timeseddel", "timesedlen", "registrér tid", "registrere tid", "registrerer jeg tid", "registrerer vi tid", "logger jeg tid",
            "registrér timer", "registrere timer", "my time", "my hours", "timesheet*", "time sheet", "time tracking", "time registration", "log time",
            "log my time", "log hours", "log my hours", "track time", "track my time"), VoiceView.Time),
        (Phrases("generelle indstilling*", "indstilling*", "general settings", "settings", "preferences"), VoiceView.Settings),
    ];

    private static readonly string[][] ProjectWords = Phrases("projekt", "projektet", "projekter", "projekterne", "project", "projects");

    private static readonly string[][] ImportVerbs = Phrases("importere", "importerer", "importing", "hente ind", "bring in");

    private static readonly string[][] ImportWords = Phrases("importér", "import", "imports", "importen", "importerne", "importeringer", "importeringerne");

    private static readonly string[][] ImportObjects = Phrases(
        "opgaver", "opgaverne", "sager", "sagerne", "issues", "tasks", "tickets", "data", "jira", "trello", "linear", "azure devops", "devops", "github",
        "monday", "youtrack", "csv", "csv-fil*", "fil", "file");

    private static readonly string[][] CreateVerbs = Phrases(
        "opret", "oprette", "opretter", "lav", "lave", "laver", "tilføj", "tilføje", "tilføjer", "create", "creating", "make", "add", "adding");

    /// <summary>Words that lead into a new sprint's start: "der starter", "starting", "beginning".</summary>
    private static readonly string[][] SprintLeads = Phrases(
        "der starter", "som starter", "starter", "starte", "startende", "med start", "begynder", "starting", "starts", "start",
        "beginning", "begins", "which starts", "that starts", "kaldt", "uge", "week");

    private static readonly string[][] NewWords = Phrases("ny", "nyt", "nye", "new", "another", "endnu et", "endnu en");

    private static readonly string[][] MemberWords = Phrases(
        "medlem", "medlemmer", "medlemmerne", "medlemsliste*", "member", "members", "member list", "bruger", "brugere", "brugerne", "user", "users");

    private static readonly string[][] InviteVerbs = Phrases("invitér", "invitere", "inviterer", "invite", "inviting");

    private static readonly string[][] Someone = Phrases(
        "nogen", "en person", "personer", "folk", "kollega", "kollegaer", "kolleger", "someone", "somebody", "people", "a person", "colleague", "colleagues",
        "teammate", "teammates");

    /// <summary>"How do I", "where do I find": asks for the page where it is done.</summary>
    private static readonly string[][] HowTo = Phrases(
        "hvordan", "hvordan gør", "hvor", "hvor finder", "hvor ser", "how do", "how does", "how can", "how to", "how", "where do", "where can", "where", "where's", "how does one", "find", "finder",
        "see", "hvordan ser", "hvordan åbner", "hvordan viser");

    /// <summary>After "how do I": the page is looked for, not the thing done there.</summary>
    private static readonly HashSet<string> Looking = new(new[]
    {
        "find", "finde", "finder", "see", "se", "ser", "view", "show", "vise", "viser", "open", "åbne", "åbner",
    }.Select(Fold));

    /// <summary>Stop words that make a sentence about a page: "medlemmerne er her", "the settings are on".</summary>
    private static readonly HashSet<string> Remarks = new(new[]
    {
        "is", "are", "was", "be", "been", "being", "will", "would", "should", "can", "need", "needs", "have", "it's", "that's", "i'm", "we're",
        "er", "var", "bliver", "blev", "har", "skal", "kan", "vil", "må",
    }.Select(Fold));

    private static readonly string[][] Wishes = Phrases(
        "jeg vil gerne", "jeg vil", "jeg skal", "vi vil gerne", "vi vil", "vi skal", "lad os", "i want to", "i'd like to", "i would like to", "i need to", "we want to",
        "we need to", "let's", "help me");

    /// <summary>Where the page is, said for good measure: "into Kupro", "arbejdsområdets indstillinger".</summary>
    private static readonly string[][] Here = Phrases("kupro", "kupros", "kupro's", "workspace", "workspace's", "arbejdsområde*", "side", "siden", "page");

    private static readonly HashSet<string> Articles = ["en", "et", "den", "det", "de", "the", "a", "an"];

    private static readonly HashSet<string> Negations =
        ["ikke", "ik", "aldrig", "not", "never", "don't", "dont", "doesn't", "isn't", "isnt", "aren't", "wasn't", "won't", "wont",
         "can't", "cant", "cannot", "shouldn't", "undlad", "nej", "no"];

    private static readonly string[][] NegationPhrases = Phrases("lad være", "lad vaere", "hold op");

    private static readonly HashSet<string> Pronouns = ["den", "det", "denne", "dette", "this", "it", "that", "that's", "it's", "this's", "the"];

    private static readonly HashSet<string> PronounTails = ["her", "der", "one", "is", "er"];

    /// <summary>Words that name a kind of thing, not which one: "the issue" is the one on screen.</summary>
    private static readonly HashSet<string> Generic =
        ["issue", "issues", "opgave", "opgaven", "opgaver", "sag", "sagen", "ticket", "tickets", "task", "tasken", "item", "card",
         "kort", "kortet", "story", "bug", "bugs", "fejl", "fejlen"];

    private static readonly HashSet<string> GenericStems = new(Generic.Select(Stem));

    private static readonly HashSet<string> Stop = new(new[]
    {
        "the", "a", "an", "this", "that", "these", "those", "it", "its", "of", "on", "in", "into", "to", "for", "with", "from", "at",
        "by", "as", "is", "are", "was", "be", "been", "being", "my", "our", "your", "me", "i", "i'm", "i'll", "im", "we", "we're", "you",
        "he", "she", "they", "them", "and", "or", "but", "so", "then", "now", "just", "please", "also", "still", "yet", "already",
        "up", "over", "again", "its", "it's", "that's", "there", "here", "some", "all", "will", "would", "should", "can", "need", "needs",
        "den", "det", "de", "en", "et", "i", "på", "til", "for", "af", "med", "fra", "om", "ved", "som", "er", "var", "bliver", "blev",
        "har", "have", "og", "eller", "men", "så", "nu", "lige", "bare", "også", "stadig", "endnu", "allerede", "jeg", "mig", "min",
        "mit", "mine", "vi", "os", "vores", "du", "dig", "din", "dit", "han", "hun", "dem", "man", "der", "her", "hvor", "at", "skal",
        "kan", "vil", "må", "nok", "over", "op", "ned", "igen", "denne", "dette", "with", "work", "of", "about", "yeah", "ok",
        "ud", "ind", "out", "off", "gerne", "godt", "to", "lad", "os", "let's", "lets", "dag", "today", "yesterday", "tomorrow",
    }.Select(Fold));

    /// <summary>Every word a cue uses: never a person's name or a title word.</summary>
    private static readonly HashSet<string> Lexicon = new(
        new[] { Fillers, SprintNone, SprintNext, SprintCurrent, EstimateVerbs, TakeVerbs, AssignVerbs, RemoveVerbs, Nobody, Me, MoveVerbs, NavVerbs, FilterVerbs, BoardWords, PlanWords, ListWords }
            .SelectMany(p => p).SelectMany(w => w)
            .Concat(States.SelectMany(s => s.Words))
            .Select(w => w.TrimEnd('*')));

    private static readonly HashSet<string> QuestionWords = new(new[]
    {
        "hvad", "hvem", "hvor", "hvornår", "hvorfor", "hvordan", "hvilken", "hvilke", "hvilket", "er", "har", "skal", "kan", "bør",
        "mon", "må", "what", "what's", "whats", "who", "who's", "where", "when", "why", "how", "which", "is", "are", "was", "were",
        "has", "have", "had", "should", "shall", "do", "does", "did", "can", "could", "would", "will", "isn't", "aren't",
    }.Select(Fold));

    private static readonly Dictionary<string, decimal> Units = new()
    {
        ["time"] = 1,
        ["timer"] = 1,
        ["timers"] = 1,
        ["t"] = 1,
        ["h"] = 1,
        ["hr"] = 1,
        ["hrs"] = 1,
        ["hour"] = 1,
        ["hours"] = 1,
        ["dag"] = 8,
        ["dage"] = 8,
        ["dags"] = 8,
        ["dages"] = 8,
        ["arbejdsdag"] = 8,
        ["arbejdsdage"] = 8,
        ["d"] = 8,
        ["day"] = 8,
        ["days"] = 8,
        ["uge"] = 40,
        ["uger"] = 40,
        ["ugers"] = 40,
        ["w"] = 40,
        ["week"] = 40,
        ["weeks"] = 40,
        ["minut"] = 1m / 60,
        ["minutter"] = 1m / 60,
        ["min"] = 1m / 60,
        ["minute"] = 1m / 60,
        ["minutes"] = 1m / 60,
    };

    /// <summary>Number words up to 99 in Danish and English ("tolv", "enogtyve", "twenty-one").</summary>
    private static readonly Dictionary<string, decimal> NumberWords = BuildNumbers();

    private static readonly string SpokenNumbers = string.Join('|', NumberWords.Keys
        .Where(k => k is not ("a" or "an" or "et"))
        .OrderByDescending(k => k.Length).Select(k => Regex.Escape(k).Replace("-", @"[\s-]")));

    // After SpokenNumbers, which they use: static fields start in the order they are written.
    /// <summary>A short word, then digits that are no amount: "kub 12", "Q12"; not "kop 3 timer" or "cup to".</summary>
    private static readonly Regex SoundAlikeKey = new(
        $@"(?<![\p{{L}}\d'’])(?<w>\p{{L}}{{1,5}})(?:[\s.\-]*|\s+(?:nummer|number|nr\.?|no\.?)\s*)(?<n>\d{{1,6}})(?![\p{{L}}\d]){NotAnAmount}",
        Options, TimeSpan.FromMilliseconds(100));

    /// <summary>A number followed by a unit is an amount: "3 timer", "2 dagen", "3 gange", "5 %".</summary>
    private const string NotAnAmount =
        @"(?!\s*(?:timer?|timen|t|hours?|hrs?|h|dag|dage|dagen|dages|days?|d|uger?|ugen|weeks?|minut|minutter|minutes?|min|point|points?|%|procent|percent|gange?|times)(?![\p{L}\d]))";

    /// <summary>Number words after "opgave" or "bug", without "to" and "en": "the Safari bug to Søren" is no bug 2.</summary>
    private static readonly string NounNumbers = string.Join('|', NumberWords.Keys
        .Where(k => k is not ("a" or "an" or "et" or "en" or "to"))
        .OrderByDescending(k => k.Length).Select(k => Regex.Escape(k).Replace("-", @"[\s-]")));

    /// <summary>
    /// "opgave 12", "sagen nummer 3", "task #12", "issue twelve"; not "en ny opgave 3 …", "opgaven 12 timer" (an
    /// estimate) or "5 opgaver".
    /// </summary>
    private static readonly Regex IssueNoun = new(
        $@"(?<!\b(?:en|et|a|an|ny|nyt|new|\d+)\s+)(?<![\p{{L}}\d])(?:opgaven|opgave|sagen|sag|issue|task|ticket|bug)\b(?:\s+(?:nummer|number|nr\.?|no\.?))?\s*#?\s*(?<n>\d+|{NounNumbers})(?![\p{{L}}\d]){NotAnAmount}",
        Options, TimeSpan.FromMilliseconds(100));

    private static Dictionary<string, decimal> BuildNumbers()
    {
        string[] da = ["nul", "en", "to", "tre", "fire", "fem", "seks", "syv", "otte", "ni", "ti", "elleve", "tolv", "tretten", "fjorten",
            "femten", "seksten", "sytten", "atten", "nitten"];
        string[] en = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve",
            "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];
        (string Da, string En, int N)[] tens = [("tyve", "twenty", 20), ("tredive", "thirty", 30), ("fyrre", "forty", 40),
            ("halvtreds", "fifty", 50), ("tres", "sixty", 60), ("halvfjerds", "seventy", 70), ("firs", "eighty", 80), ("halvfems", "ninety", 90)];
        var numbers = new Dictionary<string, decimal> { ["et"] = 1, ["én"] = 1, ["a"] = 1, ["an"] = 1 };
        for (var i = 0; i < 20; i++)
        {
            numbers[da[i]] = i;
            numbers[en[i]] = i;
        }

        foreach (var (d, e, n) in tens)
        {
            numbers[d] = n;
            numbers[e] = n;
            for (var u = 1; u < 10; u++)
            {
                numbers[$"{da[u]}og{d}"] = n + u;
                numbers[$"{e}-{en[u]}"] = n + u;
            }
        }

        return numbers;
    }

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"(?<key>\b[A-Za-z][A-Za-z0-9]{1,9}-\d+\b)|(?<num>\d+(?:[.,]\d+)?[a-zA-Z]?\b)|(?<word>[\p{L}\p{N}]+(?:['’\-][\p{L}\p{N}]+)*)", Options, 200)]
    private static partial Regex TokenPattern();

    [GeneratedRegex(@"^(?<n>\d+(?:[.,]\d+)?)(?<u>[a-z])$", Options, 200)]
    private static partial Regex UnitSuffix();

    [GeneratedRegex(@"[,.](?!\d)|[;!?:]|\s[–-]\s", Options, 200)]
    private static partial Regex Punctuation();

    [GeneratedRegex(@"\s+(?:og\s+så|og|and\s+then|and|then|samt|plus|men|but)\s+", Options, 200)]
    private static partial Regex Conjunction();

    [GeneratedRegex(@"^\s*(?:(?:øh+m*|æh+m*|hm+|u+m+|u+h+m*|er(?=,)|so|okay|ok|altså|ja|jo|yeah|yes|nå|well|hey|hej)\b[\s,.!…]*)+", Options, 200)]
    private static partial Regex Fillers0();

    [GeneratedRegex(@"^(?:(?:kan|kunne|vil|ville|gider)\s+du|(?:can|could|would|will)\s+you|please)\b(?:\s+(?:lige|godt|please|just|venligst|ikke))*[\s,]*", Options, 200)]
    private static partial Regex Polite();

    [GeneratedRegex(@"[\s,]*\b(?:tak|please|thanks|venligst)[.!]*$", Options, 200)]
    private static partial Regex PoliteEnd();

    private const string RenameFillers = @"(?:\s+(?:lige|bare|venligst|nu|just|please|now))*";
    private const string ThisIssue = @"den\s+her(?:\s+(?:opgave|sag|issue))?|denne(?:\s+(?:opgave|sag|issue))?|opgaven|sagen|this\s+(?:one|issue|task|ticket|bug)|the\s+(?:issue|task|ticket)";
    private const string Quotation = @"[""“”„«»][^""“”„«»]+[""“”«»]";

    /// <summary>Before "X til Y". Not "omdøbt/renamed": that tells what was done.</summary>
    [GeneratedRegex(@"\b(?:(?:omdøb(?:e|er)?|rename|retitle)|(?:ændre?|ændrer|skifte?|skifter|ret|rette|retter|opdatere?|sæt|sætte|sætter|change|update|set|edit|fix)" + RenameFillers + @"\s+(?:titlen|navnet|overskriften|the\s+(?:title|name)|its\s+(?:title|name)))" + RenameFillers + @"(?:\s+(?:på|for|af|of|on|for))?(?=[\s:])", Options, 200)]
    private static partial Regex RenameCue();

    [GeneratedRegex(@"(?:^|\s)(?:til\s+at\s+(?:være|hedde)|til|to\s+be|to)\s*:?\s+|\s*:\s+", Options, 200)]
    private static partial Regex RenameTo();

    /// <summary>"Kald KUP-3 for Y", "call this one Y", "giv KUP-3 titlen Y". A bare "it" needs quotes: "call it a day" is chat.</summary>
    [GeneratedRegex(@"\b(?:(?:kald(?:e|er)?|call)" + RenameFillers + @"\s+(?:(?<ref>[A-Z][A-Z0-9]{1,9}-\d+|" + ThisIssue + "|" + Quotation + @")(?:\s+for)?\s*:?\s+(?<title>\S.*)|(?<ref>den|det|it|this)\s+(?:for\s+)?(?<title>" + Quotation + @".*)|(?<ref>den)\s+for\s+(?<title>\S.*))|(?:giv(?:e|er)?|give)" + RenameFillers + @"\s+(?<ref>[A-Z][A-Z0-9]{1,9}-\d+|" + ThisIssue + "|" + Quotation + @"|den|it)\s+(?:titlen|navnet|en\s+ny\s+titel|a\s+new\s+title|the\s+(?:title|name))\s*:?\s+(?<title>\S.*))$", Options, 200)]
    private static partial Regex CallCue();

    [GeneratedRegex(@"^(?<ref>.*?)\s*\b(?:skal|bør|should|must|needs\s+to|has\s+to)\s+(?:(?:nu|lige|bare|hellere|i\s+stedet|now|rather|instead|just)\s+)*(?:hedde|omdøbes\s+til|kaldes(?:\s+for)?|be\s+(?:called|named|titled|renamed\s+to)|(?<=\b(?:titlen|navnet|title|name)\b.*)(?:være|be))\s*:?\s+(?<title>\S.*)$", Options, 200)]
    private static partial Regex ShallBeCalled();

    /// <summary>"titlen på KUP-3 (skal være …)".</summary>
    [GeneratedRegex(@"^\s*(?:titlen|navnet|the\s+(?:title|name))(?:\s+(?:på|for|af|of|on))?\s*", Options, 200)]
    private static partial Regex TitleOf();

    /// <summary>A quoted title with more said after it: "til “Søgning” og luk den".</summary>
    [GeneratedRegex(@"^[""“”„«»](?<title>[^""“”„«»]+)[""“”«»]\s*(?:,|\.\s|(?:og|and|then|så)\b)", Options, 200)]
    private static partial Regex QuotedTitle();

    /// <summary>About a title or a name, without a new one.</summary>
    [GeneratedRegex(@"\b(?:omdøb\w*|renam\w*|retitle|titlen|hedde|hedder|the\s+title\s+(?:of|on|is)|(?:be|is|was)\s+(?:called|named|titled))\b", Options, 200)]
    private static partial Regex TitleTalk();

    /// <summary>
    /// A new sprint (task 048 D9): "lav et nyt sprint", "nyt sprint", "create another sprint", "opret et sprint". Only the
    /// imperative and present: "vi har lavet et nyt sprint" and "created a new sprint" tell what was done.
    /// </summary>
    [GeneratedRegex(@"(?:\b(?<verb>opret|oprette|opretter|lav|lave|laver|create|make|start|add|planlæg|planlægge|planlægger|plan|tilføj|tilføje|tilføjer|set\s+up)\s+(?:(?:lige|just|please)\s+)?)?\b(?:(?:et|a|an|en)\s+)?(?:nyt|nye|ny|new|another|endnu\s+et|one\s+more)\s+sprint\b|\b(?<verb>opret|oprette|lav|lave|create|make|add|tilføj)\s+(?:(?:lige|just|please)\s+)?(?:et|a|an)\s+sprint\b", Options, 200)]
    private static partial Regex NewSprintCue();

    [GeneratedRegex(@"\b20\d{2}-\d{2}-\d{2}\b", Options, 200)]
    private static partial Regex IsoDate();

    private const string Months = @"januar|january|jan|februar|february|feb|marts|march|mar|april|apr|maj|may|juni|june|jun|juli|july|jul|august|aug|september|sept|sep|oktober|october|okt|oct|november|nov|december|dec";

    /// <summary>"4. januar", "den 4. januar 2027", "the 4th of January".</summary>
    [GeneratedRegex(@"\b(?:(?:den|the)\s+)?(?<d>\d{1,2})(?:\.|st|nd|rd|th)?\s+(?:of\s+)?(?<m>" + Months + @")\b\.?(?:\s+(?<y>20\d{2})\b)?", Options, 200)]
    private static partial Regex DayMonth();

    /// <summary>"January 4", "March 1st, 2027".</summary>
    [GeneratedRegex(@"\b(?<m>" + Months + @")\b\.?\s+(?:the\s+)?(?<d>\d{1,2})(?:st|nd|rd|th)?\b(?:,?\s+(?<y>20\d{2})\b)?", Options, 200)]
    private static partial Regex MonthDay();

    /// <summary>
    /// "i februar", "in March 2027", "i maj": the month's first Monday. English "may" only after "in". "jan", "mar",
    /// "jun" and "jul" are left out: a name, a verb, and "jul" is Christmas.
    /// </summary>
    [GeneratedRegex(@"\b(?<m>januar|january|februar|february|feb|marts|march|april|apr|maj|(?<=\bin\s+)may|juni|june|juli|july|august|aug|september|sept|sep|oktober|october|okt|oct|november|nov|december|dec)\b\.?(?:\s+(?<y>20\d{2})\b)?", Options, 200)]
    private static partial Regex MonthAlone();

    /// <summary>"for 2027", "next year": the year's first Monday.</summary>
    [GeneratedRegex(@"\b(?:(?<y>20\d{2})|næste\s+år|next\s+year)\b", Options, 200)]
    private static partial Regex YearSaid();

    [GeneratedRegex(@"\b(?:(?:næste|på|kommende|next|on|this|coming|this\s+coming)\s+)?(?<w>mandag|tirsdag|onsdag|torsdag|fredag|lørdag|søndag|monday|tuesday|wednesday|thursday|friday|saturday|sunday)\b", Options, 200)]
    private static partial Regex Weekday();

    [GeneratedRegex(@"\b(?:næste\s+uge|next\s+week|ugen\s+efter|the\s+week\s+after)\b", Options, 200)]
    private static partial Regex NextWeek();

    [GeneratedRegex(@"\b(?:i\s+dag|today|(?<tomorrow>i\s+morgen|tomorrow))\b", Options, 200)]
    private static partial Regex TodayOrTomorrow();

    [GeneratedRegex(@"\b(?:skriv(?:e)?(?:\s+en\s+(?:kommentar|note))?|kommentér|kommenter|kommentar|tilføj\s+(?:en\s+)?(?:kommentar|note)|lav\s+en\s+(?:kommentar|note)|notér|noter|comment|add\s+(?:a\s+)?(?:comment|note)|leave\s+a\s+(?:comment|note)|write(?:\s+a\s+(?:comment|note))?|note)\b", Options, 200)]
    private static partial Regex CommentCue();

    /// <summary>"på KUP-3: …", "on this: …".</summary>
    [GeneratedRegex(@"^\s*(?:(?:på|til|i|ved|on|to|for)\s+)?(?:(?<ref>[A-Z][A-Z0-9]{1,9}-\d+)\b\s*(?:[:,–-]\s*|(?:at|that|saying)\s+)?|(?<ref>den\s+her|det\s+her|denne|dette|this\s+one|this|it)\b\s*(?:[:,–-]\s*|(?:at|that|saying)\s+))(?<text>\S.*)$", Options, 200)]
    private static partial Regex CommentOnRef();

    /// <summary>": …", "at …": about the issue just named, or the one on screen.</summary>
    [GeneratedRegex(@"^\s*(?:[:–-]\s*|(?:at|that|saying)\s+)(?<text>\S.*)$", Options, 200)]
    private static partial Regex CommentHere();

    /// <summary>"på login-fejlen: …".</summary>
    [GeneratedRegex(@"^\s*(?:på|til|i|ved|on|to|for)\s+(?<ref>[^:]{2,60}?)\s*(?::\s*|\s(?:at|that|saying)\s+)(?<text>\S.*)$", Options, 200)]
    private static partial Regex CommentOnTitle();

    [GeneratedRegex(@"\b(?:opret\w*|lav|lave|tilføj|registrér|registrer|create|add|make|file|log|open|report|raise)\s+(?:lige\s+)?(?:(?:en|et|a|an)\s+)?(?:(?:ny|nyt|new)\s+)?(?:opgave|sag|fejl|bug|issue|task|story|ticket|fejlrapport|bug\s+report)\b|^(?:(?:en|et|a|an)\s+)?(?:ny|nyt|new)\s+(?:opgave|sag|fejl|bug|issue|task|story|ticket)\b", Options, 200)]
    private static partial Regex CreateCue();

    // A creation verb, "ny/new" or "form" must be said: "vis den her opgave" and "vis fejl i …" are places, not the form.
    [GeneratedRegex(@"\b(?:(?:opret\w*|lav|lave|tilføj|create|add|make|file|log|open|report)\s+(?:(?:en|et|a|an|the)\s+)?(?:(?:ny|nyt|new)\s+)?(?:opgave|sag|fejl|bug|issue|task|ticket)|(?:ny|nyt|new)\s+(?:opgave|sag|fejl|bug|issue|task|ticket)|(?:opgave|sag|fejl|bug|issue|task|ticket)(?=[\s-]*(?:formular|form\b|dialog)))(?:[\s-]*(?:formular(?:en)?|form|dialog(?:en)?))?\b", Options, 200)]
    private static partial Regex NewIssueCue();

    /// <summary>Optionally the project ("i kundeportalen"), then the title after ":" or "om/about".</summary>
    [GeneratedRegex(@"^(?:\s+(?:i|til|på|for|in|on|to|under)\s+(?<proj>[^:,]{1,40}?))?\s*(?:[:,–-]\s*|(?:om|for|about|that|at|til|to|called|kaldet|titled|where|hvor|med\s+titlen|der\s+hedder)\s+)(?<text>\S.*)$", Options, 200)]
    private static partial Regex CreateRest();

    /// <summary>The title only: "for translating the portal to Swedish" names no project.</summary>
    [GeneratedRegex(@"^\s*(?:[:,–-]\s*|(?:om|for|about|that|at|til|to|called|kaldet|titled|where|hvor|med\s+titlen|der\s+hedder)\s+)(?<text>\S.*)$", Options, 200)]
    private static partial Regex CreateRestTitle();

    [GeneratedRegex(@"^(?:at|that)\s+", Options, 200)]
    private static partial Regex LeadingThat();
}
