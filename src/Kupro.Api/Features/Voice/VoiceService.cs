using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kupro.Api.Data;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Ai;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Sprints;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Polly.Timeout;

namespace Kupro.Api.Features.Voice;

/// <summary>
/// Voice control (task 036): reads one push-to-talk utterance into proposed changes, a place to open, or nothing, and
/// transcribes dictation. Changes nothing itself: clients apply proposals through the issue endpoints, as the person.
/// Issue references are matched by our own search and every place is checked against this workspace, so a target the
/// person can't see is never produced. Audio is kept in memory for the call and dropped (ADR-015 IMP-004).
/// </summary>
public sealed partial class VoiceService(
    IDbContextFactory<KuproDbContext> dbFactory,
    WorkspaceContext workspace,
    IssueService issues,
    IVoiceInterpreter interpreter,
    ISpeechToText speech,
    AiRouter router,
    AiConnectionService connections,
    MeetingBudget budget,
    IOptions<VoiceOptions> options,
    VoiceMetrics metrics,
    TimeProvider clock,
    ILogger<VoiceService> logger)
{
    /// <summary>Below this, a change waits for a tap even with "apply without asking" on (as full auto, task 015).</summary>
    public const double SureConfidence = MeetingService.AutoApplyConfidence;

    private const int IssueHintLimit = 60;

    /// <summary>How far back the speaker's own voice changes count as "recent" for "den også" (task 048).</summary>
    private static readonly TimeSpan RecentWindow = TimeSpan.FromMinutes(5);

    private const int RecentLimit = 3;

    /// <summary>Whisper reads only the last 224 tokens of a prompt; this keeps the hint well inside that.</summary>
    private const int HintMaxLength = 600;

    /// <summary>Tidy-up may fix a word's spelling, not swap it: at most this share of a word's letters may change.</summary>
    private const double MaxSpellingChange = 0.34;

    private static readonly KeywordVoiceInterpreter Keywords = new();

    /// <summary>Reads typed or already transcribed text: the CLI's <c>kupro say</c>, tests, and the web after transcription.</summary>
    public async Task<IssueResult<VoiceInterpretation>> InterpretAsync(VoiceInterpretRequest request, CancellationToken ct) =>
        await ReadAsync(request.Text.Trim(), request.Issue, request.Project, request.Language ?? await LanguageAsync(ct), ct);

    /// <summary>Transcribes one utterance (WAV) and reads it. Browser only.</summary>
    public async Task<IssueResult<VoiceInterpretation>> InterpretAudioAsync(Stream wav, VoiceAudioQuery query, CancellationToken ct)
    {
        var language = query.Language ?? await LanguageAsync(ct);
        var heard = await TranscribeAsync(wav, language, hinted: true, ct);
        if (heard.Error is { } error)
        {
            return error;
        }

        return string.IsNullOrWhiteSpace(heard.Value)
            ? None("", VoiceReason.NothingHeard, ExtractorKind.Keyword, spent: false)
            : await ReadAsync(heard.Value.Trim(), query.Issue, query.Project, language, ct);
    }

    /// <summary>Dictation: the words as said, and with <c>tidy</c> a suggestion that only fixes spelling and punctuation.</summary>
    public async Task<IssueResult<VoiceTranscription>> TranscribeAsync(Stream wav, VoiceTranscribeQuery query, CancellationToken ct)
    {
        var language = query.Language ?? await LanguageAsync(ct);
        // No hint: with one, a dictated lone name reads as the hint echoed on noise and would be dropped.
        var heard = await TranscribeAsync(wav, language, hinted: false, ct);
        if (heard.Error is { } error)
        {
            return error;
        }

        var text = heard.Value!.Trim();
        var tidied = query.Tidy && text.Length > 0 ? await TidyAsync(text, language, ct) : null;
        return new VoiceTranscription(text, tidied is not null && tidied != text ? tidied : null);
    }

    // ---------------------------------------------------------------- audio

    private async Task<IssueResult<string>> TranscribeAsync(Stream wav, string language, bool hinted, CancellationToken ct)
    {
        if (await router.ResolveAsync(AiCapability.Transcription, language, ct) is not { } route)
        {
            return new IssueError("transcription_unavailable", $"No speech-to-text model is configured for '{language}'.");
        }

        // A workspace's own key that its vendor refused stops the microphone; Kupro's key is never used instead (ADR-022).
        if (route.Rejected)
        {
            return ConnectionRejected();
        }

        // Speech has no free fallback, so a spent budget stops the microphone (ADR-013); typed text still works.
        if (!route.OwnKey && await budget.CheckAsync(ct) != BudgetState.Available)
        {
            return new IssueError("ai_budget_spent",
                "This workspace's AI hours are used up for this month, so the microphone is off until next month. Typing still works.");
        }

        Transcription transcription;
        try
        {
            transcription = await speech.TranscribeAsync(wav, language, hinted && options.Value.TranscriptionHint ? await HintAsync(ct) : null, route.Route, ct);
        }
        catch (HttpRequestException ex) when (route.OwnKey && Refused(ex))
        {
            await connections.RejectAsync(route.ConnectionId!.Value, $"{(int)ex.StatusCode!.Value} {ex.StatusCode}", ct);
            return ConnectionRejected();
        }
        catch (Exception ex) when (IsTransient(ex, ct))
        {
            // Kupro's own key refused, or the vendor down: an operator problem, never a 500 for the person.
            LogTranscriptionFailed(logger, ex);
            return new IssueError("transcription_unavailable", "Speech-to-text isn't answering right now. Typing still works.");
        }

        await budget.RecordAudioAsync(transcription.AudioSeconds, route, ct, AiFeature.Voice);
        return transcription.Text;
    }

    /// <summary>The workspace's project keys and people's names, for speech-to-text to spell (task 048 §4).</summary>
    private async Task<string?> HintAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var keys = await db.Projects.AsNoTracking().OrderBy(p => p.Key).Select(p => p.Key).ToListAsync(ct);
        var people = (await ProposalValues.PeopleAsync(db, ct)).Where(p => p.Kind == MemberKind.Human).Select(p => p.Name);
        return Hint(keys.Concat(people));
    }

    /// <summary>Whole entries joined until the next would pass the limit, so no name reaches the vendor half-spelled
    /// (a name may itself hold ", "); null for none.</summary>
    public static string? Hint(IEnumerable<string> entries, int maxLength = HintMaxLength)
    {
        var hint = new StringBuilder();
        foreach (var entry in entries.Where(e => !string.IsNullOrWhiteSpace(e)))
        {
            var separator = hint.Length == 0 ? "" : ", ";
            if (hint.Length + separator.Length + entry.Length > maxLength)
            {
                break;
            }

            hint.Append(separator).Append(entry);
        }

        return hint.Length == 0 ? null : hint.ToString();
    }

    /// <summary>Null when no model can tidy (none set up, refused, over budget or failing) or its answer changed words.</summary>
    private async Task<string?> TidyAsync(string text, string language, CancellationToken ct)
    {
        if (await router.ResolveAsync(AiCapability.VoiceCommands, language, ct) is not { Rejected: false } route
            || (!route.OwnKey && await budget.CheckAsync(ct) != BudgetState.Available))
        {
            return null;
        }

        try
        {
            var result = await interpreter.TidyAsync(text, language, route.Route, ct);
            if (result.Usage is { } usage)
            {
                await budget.RecordTokensAsync(usage, route, ct, AiFeature.Voice);
            }

            return OnlySpellingAndPunctuation(text, result.Text) ? result.Text : null;
        }
        catch (HttpRequestException ex) when (route.OwnKey && Refused(ex))
        {
            await connections.RejectAsync(route.ConnectionId!.Value, $"{(int)ex.StatusCode!.Value} {ex.StatusCode}", ct);
            return null;
        }
        catch (Exception ex) when (IsTransient(ex, ct))
        {
            LogModelFailed(logger, ex);
            return null;
        }
    }

    /// <summary>
    /// The person's words are never rewritten: the same words in the same order, each spelled at most a little
    /// differently. Case, punctuation and spacing may change.
    /// </summary>
    internal static bool OnlySpellingAndPunctuation(string original, string tidied)
    {
        static List<string> Words(string s) => Word().Matches(s).Select(m => m.Value.ToLowerInvariant()).ToList();

        var before = Words(original);
        var after = Words(tidied);
        return before.Count == after.Count && before.Zip(after).All(w =>
            w.First == w.Second || Distance(w.First, w.Second) <= Math.Max(1, (int)(Math.Max(w.First.Length, w.Second.Length) * MaxSpellingChange)));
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

    // ---------------------------------------------------------------- reading

    private async Task<IssueResult<VoiceInterpretation>> ReadAsync(string text, string? issueKey, string? projectKey, string language,
        CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var projects = await db.Projects.AsNoTracking().OrderBy(p => p.Key).Select(p => new { p.Id, p.Key, p.Name }).ToListAsync(ct);
        // "opgave 12" means the project on screen, or the only one.
        var screenKey = issueKey?.Trim() is { } k && k.LastIndexOf('-') is > 0 and var dash ? k[..dash] : projectKey?.Trim();
        var here = projects.Count == 1 ? projects[0].Key
            : projects.FirstOrDefault(p => p.Key.Equals(screenKey, StringComparison.OrdinalIgnoreCase))?.Key;
        text = VoiceReader.NormalizeKeys(text, projects.Select(p => p.Key), here);

        if (text.Length == 0)
        {
            return None(text, VoiceReason.NothingHeard, ExtractorKind.Keyword, spent: false);
        }

        // The screen: a key that isn't in this workspace counts as no issue on screen.
        var onScreen = issueKey?.Trim().ToUpperInvariant();
        var current = onScreen is null ? null : await db.Issues.AsNoTracking().Where(i => i.Key == onScreen)
            .Select(i => new { i.Id, i.Key, i.Title, i.State, i.AssigneeId, i.ProjectId }).SingleOrDefaultAsync(ct);
        var project = projects.FirstOrDefault(p => p.Id == current?.ProjectId)
                      ?? projects.FirstOrDefault(p => p.Key.Equals(projectKey?.Trim(), StringComparison.OrdinalIgnoreCase));
        var people = await ProposalValues.PeopleAsync(db, ct);
        var context = await ContextAsync(db, language, projects.Select(p => $"{p.Key}: {p.Name}").ToList(), people, project?.Id, project?.Key,
            current is null ? null : new IssueHint(current.Key, current.Title, ProposalValues.Camel(current.State),
                people.FirstOrDefault(p => p.Id == current.AssigneeId)?.Name), text, SprintService.LocalDay(clock.GetUtcNow()), ct);
        try
        {
            context = context with { Recent = await RecentAsync(db, ct) };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Only "den også" needs the history: without it, the command is read as if nothing was said before.
            LogRecentFailed(logger, ex);
        }

        var (reading, extractor, spent) = await ReadModelAsync(context, ct);

        var operations = new List<VoiceOperation>();
        var why = new List<VoiceReason>();
        foreach (var action in reading.Actions)
        {
            var (operation, reason) = action.Operation == ProposalOperation.CreateSprint
                ? await NewSprintAsync(db, action, project?.Key, projects.Select(p => (p.Id, p.Key, p.Name)).ToList(), context.Today!.Value, ct)
                : await OperationAsync(db, action, context.Issues, current?.Id, project?.Id, project?.Key, projects.Select(p => p.Key).ToList(), ct);
            if (operation is not null)
            {
                operations.Add(operation);
            }
            else
            {
                why.Add(reason);
            }
        }

        if (operations.Count > 0)
        {
            return new VoiceInterpretation(VoiceKind.Operations, text, operations, null, null, extractor, spent, null, []);
        }

        if (reading.Kind == VoiceKind.Navigate || reading.Navigate is not null)
        {
            var (target, reason) = await TargetAsync(db, reading.Navigate, current?.Key, project?.Id, project?.Key,
                projects.Select(p => (p.Id, p.Key, p.Name)).ToList(), people, ct);
            return target is not null
                ? new VoiceInterpretation(VoiceKind.Navigate, text, [], target, null, extractor, spent, null, [])
                : Nothing(reason);
        }

        // Heard changes that are all already so, a new sprint with no project, or one whose issue, person or sprint isn't here.
        return Nothing(why.Count == 0 ? VoiceReason.NotUnderstood
            : why.All(r => r == VoiceReason.Unchanged) ? VoiceReason.Unchanged
            : why.Contains(VoiceReason.ProjectNeeded) ? VoiceReason.ProjectNeeded
            : VoiceReason.NotFound);

        // Not understood: what it came close to, and commands to try that follow it (task 048 §5).
        VoiceInterpretation Nothing(VoiceReason reason) => reason == VoiceReason.NotUnderstood && VoiceReader.NearMiss(context) is var miss
            ? None(text, reason, extractor, spent) with { Suggestion = miss.Suggestion, Examples = miss.Examples }
            : None(text, reason, extractor, spent);
    }

    /// <summary>
    /// The offline reader, then the model (per <see cref="VoiceOptions.Reader"/>) when one serves <c>voice-commands</c>.
    /// Offline only when no model is set up, the workspace's own key was refused (never Kupro's key instead, ADR-022),
    /// Kupro's budget is spent (ADR-013), or the vendor is failing (ADR-015 IMP-007).
    /// </summary>
    private async Task<(VoiceReading Reading, ExtractorKind Kind, bool Spent)> ReadModelAsync(VoiceContext context, CancellationToken ct)
    {
        var offline = await Keywords.InterpretAsync(context, ct);
        var mode = options.Value.Reader;
        if (mode == VoiceReaderMode.Offline || (mode == VoiceReaderMode.OfflineFirst && offline.Kind != VoiceKind.None && !offline.Unsure))
        {
            return Offline(mode == VoiceReaderMode.Offline ? "mode" : "clear");
        }

        // Why the model is asked: the gap the offline reader should close (task 048).
        var why = mode == VoiceReaderMode.Model ? "mode" : offline.Kind == VoiceKind.None ? "not_understood" : "unsure";
        if (await router.ResolveAsync(AiCapability.VoiceCommands, context.Language, ct) is not { Rejected: false } route)
        {
            return Offline("no_model");
        }

        if (!route.OwnKey && await budget.CheckAsync(ct) != BudgetState.Available)
        {
            return Offline("budget", spent: true);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(options.Value.ModelTimeout);
        try
        {
            var reading = await interpreter.InterpretAsync(context, route.Route, timeout.Token);
            if (reading.Usage is { } usage)
            {
                await budget.RecordTokensAsync(usage, route, ct, AiFeature.Voice);
            }

            // A clear command the model missed still works: the offline reader is the floor, not only the fallback.
            if (reading.Actions.Count == 0 && reading.Navigate is null && offline.Kind != VoiceKind.None)
            {
                return Offline(why);
            }

            metrics.Read("model", why);
            return (Reconcile(reading, offline), reading.Usage is null ? ExtractorKind.Keyword : ExtractorKind.Model, false);
        }
        catch (HttpRequestException ex) when (route.OwnKey && Refused(ex))
        {
            await connections.RejectAsync(route.ConnectionId!.Value, $"{(int)ex.StatusCode!.Value} {ex.StatusCode}", ct);
            return Offline("refused");
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // The person is holding the button: the offline reading now beats a better one in seconds.
            return Offline("timeout");
        }
        catch (Exception ex) when (IsTransient(ex, ct))
        {
            LogModelFailed(logger, ex);
            return Offline("failed");
        }

        (VoiceReading, ExtractorKind, bool) Offline(string reason, bool spent = false)
        {
            metrics.Read("offline", reason);
            return (offline, ExtractorKind.Keyword, spent);
        }
    }

    /// <summary>
    /// The model wins, but where the offline reader heard the same change for another issue key, the change waits for a
    /// tap: one of them misheard which issue (task 048 §4).
    /// </summary>
    internal static VoiceReading Reconcile(VoiceReading model, VoiceReading offline) => model with
    {
        Actions = model.Actions.Select(a => offline.Actions.Any(o => o.Operation == a.Operation
                && ProposalValues.IsIssueKey(o.IssueReference) && ProposalValues.IsIssueKey(a.IssueReference.Trim().ToUpperInvariant())
                && !o.IssueReference.Equals(a.IssueReference.Trim(), StringComparison.OrdinalIgnoreCase))
            ? a with { Confidence = Math.Min(a.Confidence, SureConfidence / 2) }
            : a).ToList(),
    };

    /// <summary>
    /// One heard change as a proposal with its diff, or null and why: <c>unchanged</c> when the issue already is so (a
    /// rename to the title it has), else <c>notFound</c>.
    /// </summary>
    private async Task<(VoiceOperation? Operation, VoiceReason Why)> OperationAsync(KuproDbContext db, ExtractedAction action, IReadOnlyList<IssueHint> hints,
        Guid? currentId, Guid? projectId, string? projectKey, IReadOnlyList<string> projectKeys, CancellationToken ct)
    {
        Guid? issueId = null;
        List<string> candidates = [];
        if (action.Operation != ProposalOperation.CreateIssue)
        {
            (issueId, candidates) = await IssueAsync(db, action.IssueReference.Trim(), hints, currentId, projectKey, ct);
            if (issueId is null && candidates.Count == 0)
            {
                return (null, VoiceReason.NotFound);
            }
        }
        else
        {
            // A new issue goes to the project that was said, else the one on screen.
            var said = projectKeys.FirstOrDefault(k => k.Equals(action.IssueReference.Trim(), StringComparison.OrdinalIgnoreCase));
            if (said is not null && said != projectKey)
            {
                (projectKey, projectId) = (said, await db.Projects.Where(p => p.Key == said).Select(p => (Guid?)p.Id).SingleAsync(ct));
            }

            if (projectKey is null)
            {
                return (null, VoiceReason.NotFound);
            }
        }

        // "Next sprint" is the target issue's project's next sprint.
        var issueProject = issueId is { } target
            ? await db.Issues.Where(i => i.Id == target).Select(i => (Guid?)i.ProjectId).SingleAsync(ct)
            : projectId;
        if (await ProposalValues.NormalizeAsync(db, issueProject, workspace.MemberId, action.Operation, action.Value, ct) is not { } value)
        {
            return (null, VoiceReason.NotFound);
        }

        var before = issueId is { } id ? await ProposalValues.CurrentAsync(db, id, action.Operation, ct) : null;
        if (action.Operation == ProposalOperation.Title && before == value)
        {
            return (null, VoiceReason.Unchanged);
        }

        var confidence = issueId is null && action.Operation != ProposalOperation.CreateIssue ? Math.Min(action.Confidence, 0.5) : action.Confidence;
        var held = new List<VoiceHold>();
        if (confidence < SureConfidence)
        {
            held.Add(VoiceHold.LowConfidence);
        }

        if (issueId is null && action.Operation != ProposalOperation.CreateIssue)
        {
            held.Add(VoiceHold.Ambiguous);
        }

        if (action.Operation == ProposalOperation.State && value == ProposalValues.Camel(IssueState.Canceled))
        {
            held.Add(VoiceHold.Destructive);
        }

        if (action.Operation == ProposalOperation.CreateIssue)
        {
            held.Add(VoiceHold.CreateIssue);
        }

        var isField = action.Operation is not (ProposalOperation.Comment or ProposalOperation.CreateIssue);
        var refs = await db.Issues.AsNoTracking().Where(i => i.Id == issueId || candidates.Contains(i.Key))
            .Select(i => new { i.Id, Ref = new IssueRef(i.Key, i.Title, i.Type, i.State) }).ToListAsync(ct);
        return (new VoiceOperation(
            refs.FirstOrDefault(r => r.Id == issueId)?.Ref,
            candidates.Select(k => refs.FirstOrDefault(r => r.Ref.Key == k)?.Ref).OfType<IssueRef>().ToList(),
            action.Operation,
            value,
            await DisplayAsync(db, action.Operation, value, ct),
            before,
            await DisplayAsync(db, action.Operation, before, ct),
            ProposalValues.Truncate(action.Snippet, 1000),
            confidence,
            issueId is null && action.Operation != ProposalOperation.CreateIssue,
            held,
            isField ? ProposalValues.Change(action.Operation, value) : null,
            isField && before is not null ? ProposalValues.Change(action.Operation, before) : null,
            action.Operation == ProposalOperation.CreateIssue ? new CreateIssueRequest(projectKey!, value, State: IssueState.Todo) : null), default);
    }

    /// <summary>
    /// A new sprint (task 048 D9) for the project said, else the one on screen: the next name in its series, its usual
    /// length, and the first day said or the day after its last sprint (<see cref="SprintSeries"/>). Always waits for a tap.
    /// </summary>
    private static async Task<(VoiceOperation? Operation, VoiceReason Why)> NewSprintAsync(KuproDbContext db, ExtractedAction action,
        string? projectKey, IReadOnlyList<(Guid Id, string Key, string Name)> projects, DateOnly today, CancellationToken ct)
    {
        var said = action.IssueReference.Trim();
        var project = said.Length > 0
            ? projects.FirstOrDefault(p => p.Key.Equals(said, StringComparison.OrdinalIgnoreCase) || p.Name.Equals(said, StringComparison.OrdinalIgnoreCase))
            : projects.FirstOrDefault(p => p.Key == projectKey);
        if (project.Key is null)
        {
            return (null, said.Length > 0 ? VoiceReason.NotFound : VoiceReason.ProjectNeeded);
        }

        var start = SaidStart(action.Value?.Trim() ?? "");
        var sprints = await db.Sprints.AsNoTracking().Where(s => s.ProjectId == project.Id)
            .Select(s => new SprintInSeries(s.Name, s.StartDate, s.EndDate)).ToListAsync(ct);
        var next = SprintSeries.Next(sprints, today, start);
        var held = new List<VoiceHold> { VoiceHold.CreateSprint };
        if (action.Confidence < SureConfidence)
        {
            held.Insert(0, VoiceHold.LowConfidence);
        }

        return (new VoiceOperation(null, [], ProposalOperation.CreateSprint, next.Name, next.Name, null, null,
            ProposalValues.Truncate(action.Snippet, 1000), action.Confidence, false, held, null, null, null,
            new CreateSprintRequest(project.Key, next.Name, next.Start, next.End)), default);
    }

    /// <summary>
    /// A key, "this one", or words: titles of the issues the reader saw first ("login-fejlen" is "Login fejler i Safari"),
    /// then search. Several matches are candidates, never a guess.
    /// </summary>
    private async Task<(Guid? Id, List<string> Candidates)> IssueAsync(KuproDbContext db, string reference, IReadOnlyList<IssueHint> hints,
        Guid? currentId, string? projectKey, CancellationToken ct)
    {
        if (reference.Length == 0 || ThisOne().IsMatch(reference))
        {
            return (currentId, []);
        }

        // A key that was said and isn't here is not found: never a search that turns up a similar key.
        if (ProposalValues.IsIssueKey(reference.ToUpperInvariant()))
        {
            var key = reference.ToUpperInvariant();
            return (await db.Issues.Where(i => i.Key == key).Select(i => (Guid?)i.Id).SingleOrDefaultAsync(ct), []);
        }

        if (VoiceReader.MatchTitles(reference, hints, out _) is { Count: > 0 } titles)
        {
            reference = titles[0];
            if (titles.Count > 1)
            {
                return (null, [.. titles]);
            }
        }

        return await ProposalValues.ResolveIssueAsync(db, issues, projectKey, reference, ct);
    }

    /// <summary>A heard place checked against this workspace. Anything not found here is never returned.</summary>
    private async Task<(VoiceTarget? Target, VoiceReason Reason)> TargetAsync(KuproDbContext db, HeardTarget? heard,
        string? currentKey, Guid? projectId, string? projectKey, IReadOnlyList<(Guid Id, string Key, string Name)> projects,
        IReadOnlyList<MemberRef> people, CancellationToken ct)
    {
        if (heard is null)
        {
            return (null, VoiceReason.NotUnderstood);
        }

        // A project that was said wins over the one on screen; one that was said and isn't here is not found.
        var (pid, pkey) = (projectId, projectKey);
        if (heard.Project.Length > 0)
        {
            var said = projects.Where(p => p.Key.Equals(heard.Project, StringComparison.OrdinalIgnoreCase)
                    || p.Name.Equals(heard.Project, StringComparison.OrdinalIgnoreCase))
                .Select(p => ((Guid?)p.Id, (string?)p.Key)).FirstOrDefault();
            if (said.Item1 is null)
            {
                return (null, VoiceReason.NotFound);
            }

            (pid, pkey) = said;
        }
        MemberRef? assignee = null;
        if (heard.Assignee.Length > 0 && (assignee = ProposalValues.MatchPerson(people, heard.Assignee)) is null)
        {
            return (null, VoiceReason.NotFound);
        }

        switch (heard.View)
        {
            case VoiceView.Issue:
                var key = heard.Issue.Length == 0 || ThisOne().IsMatch(heard.Issue) ? currentKey : heard.Issue.ToUpperInvariant();
                var found = key is not null && await db.Issues.AnyAsync(i => i.Key == key, ct);
                return found ? (new VoiceTarget(VoiceView.Issue, key, null, null, null, null), default) : (null, VoiceReason.NotFound);
            case VoiceView.MyIssues:
                return (new VoiceTarget(VoiceView.MyIssues, null, null, null, null, null), default);
            case VoiceView.List or VoiceView.Board:
                return pkey is null
                    ? (null, VoiceReason.ProjectNeeded)
                    : (new VoiceTarget(heard.View, null, pkey, assignee, null, null), default);
            case VoiceView.Sprints:
                var sprint = pid is { } p && heard.Sprint.Length > 0 && await ProposalValues.NormalizeAsync(db, p, Guid.Empty,
                    ProposalOperation.Sprint, heard.Sprint, ct) is { } s && Guid.TryParse(s, out var sprintId)
                    ? await db.Sprints.AsNoTracking().Where(x => x.Id == sprintId).Select(x => new { x.Id, x.Name }).SingleOrDefaultAsync(ct)
                    : null;
                return (new VoiceTarget(VoiceView.Sprints, null, pkey, null, sprint?.Id, sprint?.Name), default);
            case VoiceView.Plan or VoiceView.NewIssue:
                return (new VoiceTarget(heard.View, null, pkey, null, null, null), default);
            case VoiceView.Settings:
                return Page(Owner ? VoiceView.Settings : VoiceView.Members);
            case VoiceView.AiSettings or VoiceView.Members or VoiceView.NewProject:
                return Page(heard.View);
            case VoiceView.Imports or VoiceView.NewImport:
                return Owner ? Page(heard.View) : (null, VoiceReason.OwnersOnly);
            case VoiceView.Time or VoiceView.TeamTime:
                return heard.View == VoiceView.TeamTime && !Owner ? (null, VoiceReason.OwnersOnly)
                    : await db.Workspaces.Where(w => w.Id == db.CurrentWorkspaceId).Select(w => w.TimeRegistration).SingleAsync(ct) ? Page(heard.View)
                    : (null, VoiceReason.TimeOff);
            default:
                return (null, VoiceReason.NotUnderstood);
        }
    }

    private bool Owner => workspace.Role == WorkspaceRole.Owner;

    private static (VoiceTarget?, VoiceReason) Page(VoiceView view) => (new VoiceTarget(view, null, null, null, null, null), default);

    /// <summary>A new sprint's first day as heard: a day, or a year or month alone (its first Monday); anything else is no date.</summary>
    internal static DateOnly? SaidStart(string value) =>
        YearOnly().IsMatch(value) ? SprintSeries.FirstMonday(int.Parse(value, CultureInfo.InvariantCulture))
        : DateOnly.TryParseExact(value, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month) ? SprintSeries.FirstMonday(month)
        : DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day
        : null;

    private static async Task<VoiceContext> ContextAsync(KuproDbContext db, string language, IReadOnlyList<string> projects,
        IReadOnlyList<MemberRef> people, Guid? projectId, string? projectKey, IssueHint? current, string utterance, DateOnly today, CancellationToken ct)
    {
        var active = new[] { IssueState.Backlog, IssueState.Todo, IssueState.InProgress, IssueState.InReview };
        var hints = await db.Issues.AsNoTracking()
            .Where(i => (projectId == null || i.ProjectId == projectId) && active.Contains(i.State))
            .OrderByDescending(i => i.SprintId != null).ThenByDescending(i => i.UpdatedAt).Take(IssueHintLimit)
            .Select(i => new { i.Key, i.Title, i.State, i.AssigneeId })
            .ToListAsync(ct);

        // Keys that were said are looked up in any project and any state, so the model sees the issue it was told about.
        var said = SaidKey().Matches(utterance).Select(m => m.Value.ToUpperInvariant()).Where(k => hints.All(h => h.Key != k)).Distinct().ToList();
        if (said.Count > 0)
        {
            hints.AddRange(await db.Issues.AsNoTracking().Where(i => said.Contains(i.Key))
                .Select(i => new { i.Key, i.Title, i.State, i.AssigneeId }).ToListAsync(ct));
        }
        var sprints = projectId is null ? [] : await db.Sprints.AsNoTracking()
            .Where(s => s.ProjectId == projectId && s.State != SprintState.Closed)
            .OrderBy(s => s.StartDate).Select(s => s.Name).ToListAsync(ct);
        return new VoiceContext(
            language,
            projects,
            people.Where(p => p.Kind == MemberKind.Human).Select(p => p.Name).ToList(),
            sprints,
            hints.OrderBy(h => h.Key, StringComparer.Ordinal)
                .Select(h => new IssueHint(h.Key, h.Title, ProposalValues.Camel(h.State), people.FirstOrDefault(p => p.Id == h.AssigneeId)?.Name))
                .ToList(),
            projectKey,
            current,
            utterance,
            today);
    }

    /// <summary>
    /// The speaker's own voice changes of the last few minutes, newest first, one per thing said and issue; null when
    /// none. From the activity log, so only what they applied counts, not what was merely proposed; a change they undid
    /// (the browser sends Undo by voice without the words) no longer counts.
    /// </summary>
    private async Task<IReadOnlyList<RecentChange>?> RecentAsync(KuproDbContext db, CancellationToken ct)
    {
        var since = clock.GetUtcNow() - RecentWindow;
        var memberId = workspace.MemberId;
        var entries = await db.Activity.AsNoTracking()
            .Where(a => a.ActorId == memberId && a.Via == Surface.Voice && a.Said != null && a.CreatedAt >= since
                && db.Issues.Any(i => i.Id == a.IssueId)
                && !db.Activity.Any(u => u.IssueId == a.IssueId && u.ActorId == memberId && u.Via == Surface.Voice
                    && u.Said == null && u.CreatedAt > a.CreatedAt))
            .OrderByDescending(a => a.CreatedAt).Take(RecentLimit * 4)
            .Select(a => new { a.Said, a.Kind, a.Data, Key = db.Issues.Where(i => i.Id == a.IssueId).Select(i => i.Key).FirstOrDefault() })
            .ToListAsync(ct);
        var recent = entries.Where(e => e.Key is not null)
            .GroupBy(e => (e.Said, e.Key), (k, g) => new RecentChange(k.Said!, k.Key!, Change(g.Select(e => (e.Kind, e.Data)))))
            .Take(RecentLimit).ToList();
        return recent.Count == 0 ? null : recent;

        // One thing said can make several entries (state and sprint): their kinds and changed fields together.
        static string Change(IEnumerable<(string Kind, string? Data)> entries) => string.Join("; ", entries
            .GroupBy(e => e.Kind)
            .Select(g => g.Key == "updated"
                ? $"updated: {string.Join(", ", g.SelectMany(e => Fields(e.Data)).Distinct())}"
                : g.Key));

        static IEnumerable<string> Fields(string? data)
        {
            try
            {
                return data is null ? [] : JsonNode.Parse(data) is JsonObject o ? o.Select(p => p.Key) : [];
            }
            catch (JsonException)
            {
                return [];
            }
        }
    }

    /// <summary>A value as people read it: sprint and member names; null for "none".</summary>
    private static async Task<string?> DisplayAsync(KuproDbContext db, ProposalOperation operation, string? value, CancellationToken ct)
    {
        if (operation == ProposalOperation.Title)
        {
            return value;
        }

        if (value is null or "none")
        {
            return null;
        }

        if (!Guid.TryParse(value, out var id))
        {
            return value;
        }

        return operation switch
        {
            ProposalOperation.Sprint => await db.Sprints.Where(s => s.Id == id).Select(s => s.Name).SingleOrDefaultAsync(ct),
            ProposalOperation.Assignee => (await MemberRefs.ByIdAsync(db, [id], ct)).GetValueOrDefault(id)?.Name,
            _ => value,
        };
    }

    private async Task<string> LanguageAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var locale = await db.Users.Where(u => u.Id == workspace.UserId).Select(u => u.Locale).SingleOrDefaultAsync(ct);
        return locale == "da" ? "da" : "en";
    }

    private static VoiceInterpretation None(string text, VoiceReason reason, ExtractorKind extractor, bool spent) =>
        new(VoiceKind.None, text, [], null, reason, extractor, spent, null, []);

    private static bool Refused(HttpRequestException ex) => ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;

    private static bool IsTransient(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or TimeoutRejectedException || (ex is OperationCanceledException && !ct.IsCancellationRequested);

    private static IssueError ConnectionRejected() => new("ai_connection_rejected",
        "The workspace's own AI key was rejected by its provider, so the microphone is off. Replace the key in Settings → AI, or remove the connection to use Kupro's included hours. Typing still works.");

    [LoggerMessage(Level = LogLevel.Warning, Message = "Voice model call failed; fell back to keyword matching")]
    private static partial void LogModelFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Speech-to-text call failed; the microphone is off for this utterance")]
    private static partial void LogTranscriptionFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading recent voice changes failed; the command is read without them")]
    private static partial void LogRecentFailed(ILogger logger, Exception exception);

    /// <summary>"this one", "it", "den her": the issue on screen.</summary>
    [GeneratedRegex(@"^(?:this(?:\s+(?:one|issue|ticket|task))?|it|den\s+her|det\s+her|denne(?:\s+(?:sag|opgave))?)$", RegexOptions.IgnoreCase)]
    private static partial Regex ThisOne();

    [GeneratedRegex(@"\b[A-Z][A-Z0-9]{1,9}-\d+\b")]
    private static partial Regex SaidKey();

    [GeneratedRegex(@"^20\d{2}$")]
    private static partial Regex YearOnly();

    [GeneratedRegex(@"\w+")]
    private static partial Regex Word();
}
