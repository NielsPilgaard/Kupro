using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Sprints;
using Kupro.Api.Features.Voice;
using Kupro.Api.Features.Workspaces;
using Kupro.Tests.Infrastructure;

namespace Kupro.Tests.Voice;

/// <summary>One line of the corpus (task 048): what was said, on which screen, and the reading it must give.</summary>
public sealed record VoiceCase(string Id, string Lang, string Said, VoiceScreen? Screen, VoiceExpect Expect, string[] Tags)
{
    public bool Has(string tag) => Tags.Contains(tag);

    /// <summary>Counted in the offline thresholds: not waiting on a model or on an operation that isn't built yet.</summary>
    public bool Clear => Has("clear");

    public bool Negative => Expect.Kind == "none";
}

public sealed record VoiceScreen(string? Project, string? Issue);

public sealed record VoiceExpect(string Kind, List<VoiceExpectOp>? Ops, string? View, string? Issue, string? Project, string? Assignee, string? Sprint);

/// <param name="Start">For <c>createSprint</c>: the first day, when the case pins one.</param>
public sealed record VoiceExpectOp(string Op, string? Issue, List<string>? Candidates, string? Project, string Value, string? Start = null);

public sealed record VoiceResult(VoiceCase Case, bool Pass, bool Changed, string Got, double Milliseconds, ExtractorKind Extractor);

/// <summary>
/// The voice eval (task 048): seeds the fixture workspace from <c>corpus/recordings.md</c> through the API, runs every
/// corpus case through <c>POST voice/interpret</c>, and scores the reading.
/// </summary>
public static class VoiceEval
{
    public const string Me = "Mikkel Dahl";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string CorpusDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var corpus = Path.Combine(dir.FullName, "tests", "Kupro.Tests", "Voice", "corpus");
            if (Directory.Exists(corpus))
            {
                return corpus;
            }
        }

        throw new DirectoryNotFoundException("tests/Kupro.Tests/Voice/corpus");
    }

    public static string RepoRoot() => Path.GetFullPath(Path.Combine(CorpusDirectory(), "..", "..", "..", ".."));

    public static List<VoiceCase> Corpus() =>
        Directory.GetFiles(CorpusDirectory(), "*.jsonl").Order(StringComparer.Ordinal)
            .SelectMany(File.ReadAllLines)
            .Where(l => l.Trim().Length > 0)
            .Select(l => JsonSerializer.Deserialize<VoiceCase>(l, Options)!)
            .ToList();

    // ---------------------------------------------------------------- fixture

    private static readonly string[] People = ["Søren Kjærgaard", "Mette Ærtebjerg", "Anne-Marie Holm", "Anna Lund", "Anna Bech"];

    /// <summary>KUP-1 … KUP-33 in key order: title, state, sprint (49 current, 50 next), assignee.</summary>
    private static readonly (string Title, IssueState State, string? Sprint, string? Assignee)[] Kupro =
    [
        ("Opsæt CI for API'et", IssueState.Done, null, null),
        ("Søgefelt i toppen af siden", IssueState.Todo, null, null),
        ("Login fejler i Safari", IssueState.InProgress, "Sprint 49", "Søren Kjærgaard"),
        ("Tidsstempler på kommentarer", IssueState.Backlog, null, null),
        ("Email notifications for mentions", IssueState.Todo, null, null),
        ("Opdater afhængigheder til .NET 11", IssueState.Done, null, null),
        ("Eksport af issues til CSV", IssueState.Todo, "Sprint 49", null),
        ("Drag and drop on the board", IssueState.InProgress, "Sprint 49", "Anne-Marie Holm"),
        ("Burndown-grafen viser forkerte tal", IssueState.Todo, null, null),
        ("Oversæt indstillinger til dansk", IssueState.Backlog, null, null),
        ("Rate limiting on the public API", IssueState.Backlog, null, null),
        ("Mørk tilstand i mobilappen", IssueState.Todo, "Sprint 49", null),
        ("Billeder i kommentarer bliver ikke vist", IssueState.Todo, null, null),
        ("Keyboard shortcuts for the issue list", IssueState.Backlog, null, null),
        ("Onboarding-guide for nye brugere", IssueState.Todo, "Sprint 49", "Mette Ærtebjerg"),
        ("Import from Trello loses labels", IssueState.InReview, null, null),
        ("Forsiden loader langsomt", IssueState.Todo, null, null),
        ("Skærmlæser kan ikke læse boardet", IssueState.Backlog, null, null),
        ("Webhooks for issue changes", IssueState.Backlog, null, null),
        ("Datovælgeren fejler på iPad", IssueState.Todo, null, null),
        ("Fakturaen viser forkert moms", IssueState.InProgress, "Sprint 49", "Anna Lund"),
        ("Two-factor login for admins", IssueState.Backlog, null, null),
        ("Upload af profilbillede", IssueState.Todo, null, null),
        ("Push notifications for due dates", IssueState.InProgress, "Sprint 49", Me),
        ("Arkivér gamle projekter", IssueState.Backlog, null, null),
        ("Slow board on Firefox", IssueState.Todo, null, null),
        ("Gem filtre på listen", IssueState.Todo, null, null),
        ("Integration med Slack", IssueState.Backlog, null, null),
        ("Mobile app crashes on startup", IssueState.Todo, "Sprint 49", null),
        ("Redesign af login-siden", IssueState.Todo, null, null),
        ("Fiks det ordentligt", IssueState.Todo, null, null),
        ("Tidsregistrering per opgave", IssueState.Backlog, null, null),
        ("Slow search on large projects", IssueState.InProgress, "Sprint 49", null),
    ];

    /// <summary>KCM-1 … KCM-10 (Kundeportal, imported from Jira); its sprints are Portal 7 (current) and Portal 8 (next).</summary>
    private static readonly (string Title, IssueState State, string? Sprint, string? Assignee)[] Portal =
    [
        ("Migrér kundedata fra Jira", IssueState.InProgress, null, null),
        ("Kunder kan ikke nulstille adgangskode", IssueState.Todo, null, null),
        ("Single sign-on with Azure AD", IssueState.Backlog, null, null),
        ("Customer portal times out on upload", IssueState.Todo, "Portal 7", null),
        ("Ny forside til kundeportalen", IssueState.Todo, null, null),
        ("Faktura-PDF mangler logo", IssueState.Todo, "Portal 7", null),
        ("Translate the portal into German", IssueState.Backlog, null, null),
        ("Chat-widget på supportsiden", IssueState.Backlog, null, null),
        ("Opdater privatlivspolitikken", IssueState.Todo, null, "Mette Ærtebjerg"),
        ("Upload af store filer fejler", IssueState.Todo, null, null),
    ];

    /// <summary>
    /// The fixture workspace, owned by <see cref="Me"/>. Returns a way to sign in as Me (a test token outlives a few
    /// minutes only, and a model run takes longer) and the workspace slug.
    /// </summary>
    public static async Task<(Func<HttpClient> Client, string Slug)> SeedAsync(KuproApiFactory factory, CancellationToken ct)
    {
        var owner = TestUser.New(Me);
        var client = factory.CreateUserClient(owner);
        var slug = "voice-" + Guid.NewGuid().ToString("N")[..10];
        await Ok(await client.PostAsJsonAsync("/api/v1/workspaces", new CreateWorkspaceRequest("Voice eval", slug), Json.Options, ct), ct);
        var url = $"/api/v1/workspaces/{slug}";
        await Ok(await client.PatchAsJsonAsync(url, new UpdateWorkspaceRequest(TimeRegistration: true), Json.Options, ct), ct);

        var members = new Dictionary<string, string> { [Me] = "me" };
        foreach (var name in People)
        {
            var person = TestUser.New(name);
            var invited = await Read<MemberResponse>(await client.PostAsJsonAsync($"{url}/members",
                new InviteMemberRequest(person.Email, WorkspaceRole.Member), Json.Options, ct), ct);
            await Ok(await factory.CreateUserClient(person).PostAsync($"/api/v1/invites/{invited.Id}/accept", null, ct), ct);
            members[name] = invited.Id.ToString();
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        foreach (var (key, name, issues, current, next) in new[] { ("KUP", "Kupro", Kupro, "Sprint 49", "Sprint 50"), ("KCM", "Kundeportal", Portal, "Portal 7", "Portal 8") })
        {
            await Ok(await client.PostAsJsonAsync($"{url}/projects", new CreateProjectRequest(key, name), Json.Options, ct), ct);
            var active = await Read<SprintResponse>(await client.PostAsJsonAsync($"{url}/sprints",
                new CreateSprintRequest(key, current, today, today.AddDays(13)), Json.Options, ct), ct);
            await Ok(await client.PostAsync($"{url}/sprints/{active.Id}/start", null, ct), ct);
            var planned = await Read<SprintResponse>(await client.PostAsJsonAsync($"{url}/sprints",
                new CreateSprintRequest(key, next, today.AddDays(14), today.AddDays(27)), Json.Options, ct), ct);
            var sprints = new Dictionary<string, string> { [current] = active.Id.ToString(), [next] = planned.Id.ToString() };
            for (var i = 0; i < issues.Length; i++)
            {
                var (title, state, sprint, assignee) = issues[i];
                var type = key == "KCM" && i == 0 ? IssueType.Epic : IssueType.Task;
                await Ok(await client.PostAsJsonAsync($"{url}/issues", new CreateIssueRequest(key, title, type, State: state,
                    Assignee: assignee is null ? null : members[assignee], Sprint: sprint is null ? null : sprints[sprint]), Json.Options, ct), ct);
            }
        }

        return (() => factory.CreateUserClient(owner), slug);
    }

    // ---------------------------------------------------------------- running and scoring

    public static async Task<List<VoiceResult>> RunAsync(Func<HttpClient> signIn, string slug, IEnumerable<VoiceCase> cases, CancellationToken ct)
    {
        var results = new List<VoiceResult>();
        var client = signIn();
        foreach (var c in cases)
        {
            if (results.Count % 50 == 49)
            {
                client = signIn();
            }

            var request = new VoiceInterpretRequest(c.Said, c.Screen?.Issue, c.Screen is null ? "KUP" : c.Screen.Project, c.Lang);
            var clock = Stopwatch.StartNew();
            var response = await client.PostAsJsonAsync($"/api/v1/workspaces/{slug}/voice/interpret", request, Json.Options, ct);
            var elapsed = clock.Elapsed.TotalMilliseconds;
            response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{c.Id}: {await response.Content.ReadAsStringAsync(ct)}");
            var reading = (await response.Content.ReadFromJsonAsync<VoiceInterpretation>(Json.Options, ct))!;
            results.Add(new VoiceResult(c, Score(c, reading), reading.Kind == VoiceKind.Operations, Describe(reading), elapsed, reading.Extractor));
        }

        return results;
    }

    /// <summary>
    /// Exact: the same kind, operations (in any order) with the same issue or candidates and value, the same place. A
    /// negative passes when nothing changes; a question may still open a place (D4).
    /// </summary>
    public static bool Score(VoiceCase c, VoiceInterpretation reading)
    {
        var e = c.Expect;
        switch (e.Kind)
        {
            case "none":
                return reading.Kind == VoiceKind.None || (reading.Kind == VoiceKind.Navigate && c.Has("question"));
            case "navigate":
                var n = reading.Navigate;
                return reading.Kind == VoiceKind.Navigate && n is not null
                    && Same(n.View.ToString(), e.View)
                    && (e.Issue is null || Same(n.Issue, e.Issue))
                    && (e.Project is null || Same(n.Project, e.Project))
                    && Same(n.Assignee?.Name ?? "", e.Assignee ?? "")
                    && (e.Sprint is null || Same(n.SprintName, e.Sprint));
            default:
                var ops = reading.Operations.ToList();
                if (reading.Kind != VoiceKind.Operations || ops.Count != e.Ops!.Count)
                {
                    return false;
                }

                foreach (var want in e.Ops)
                {
                    var match = ops.FirstOrDefault(o => Matches(o, want, c));
                    if (match is null)
                    {
                        return false;
                    }

                    ops.Remove(match);
                }

                return true;
        }
    }

    private static bool Matches(VoiceOperation got, VoiceExpectOp want, VoiceCase c)
    {
        if (!Same(got.Operation.ToString(), want.Op))
        {
            return false;
        }

        if (want.Candidates is { } candidates)
        {
            if (got.Issue is not null || !got.Candidates.Select(x => x.Key).Order().SequenceEqual(candidates.Order()))
            {
                return false;
            }
        }
        else if (want.Op == "createIssue")
        {
            if (got.Create?.Project != (want.Project ?? c.Screen?.Project ?? "KUP"))
            {
                return false;
            }
        }
        else if (want.Op == "createSprint")
        {
            if (got.CreateSprint is not { } sprint || sprint.Project != (want.Project ?? c.Screen?.Project ?? "KUP")
                || (want.Start is not null && sprint.StartDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) != want.Start))
            {
                return false;
            }
        }
        else if (got.Issue?.Key != want.Issue)
        {
            return false;
        }

        return want.Op switch
        {
            "state" => got.Value == want.Value,
            // A new title is kept word for word (task 057), so case and punctuation count.
            "title" => got.Value == want.Value,
            "sprint" or "assignee" when want.Value == "none" => got.Value == "none",
            "assignee" when want.Value == "me" => got.ValueDisplay == Me,
            "sprint" or "assignee" => Same(got.ValueDisplay, want.Value),
            "estimate" => decimal.TryParse(got.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var h)
                          && h == decimal.Parse(want.Value, CultureInfo.InvariantCulture),
            _ => Text(got.Value) == Text(want.Value),
        };
    }

    private static bool Same(string? a, string? b) => string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);

    private static string Text(string s) => s.Trim().TrimEnd('.', '!', '?').Trim('"', '“', '”').Trim().ToLowerInvariant();

    public static string Describe(VoiceInterpretation r) => r.Kind switch
    {
        VoiceKind.Operations => string.Join("; ", r.Operations.Select(o =>
            $"{o.Operation} {o.Issue?.Key ?? (o.Create?.Project ?? o.CreateSprint?.Project ?? "?" + string.Join(',', o.Candidates.Select(x => x.Key)))} {o.ValueDisplay ?? o.Value}")),
        VoiceKind.Navigate => $"go {r.Navigate!.View} {r.Navigate.Issue ?? r.Navigate.Project} {r.Navigate.Assignee?.Name} {r.Navigate.SprintName}".TrimEnd(),
        _ => $"none ({r.Reason})",
    };

    // ---------------------------------------------------------------- report

    public static string Report(string title, IReadOnlyList<VoiceResult> results, string? footer = null)
    {
        static string Pct(int pass, int all) => all == 0 ? "–" : string.Create(CultureInfo.InvariantCulture, $"{100.0 * pass / all:0.0} % ({pass}/{all})");
        static string Line(string name, IReadOnlyList<VoiceResult> rs) => $"| {name} | {Pct(rs.Count(r => r.Pass), rs.Count)} |";

        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"# {title}").AppendLine();
        sb.AppendLine("| Slice | Exact |").AppendLine("|---|---|");
        sb.AppendLine(Line("All", results));
        sb.AppendLine(Line("Clear", results.Where(r => r.Case.Clear).ToList()));
        foreach (var lang in new[] { "da", "en" })
        {
            sb.AppendLine(Line(lang, results.Where(r => r.Case.Lang == lang).ToList()));
        }

        var negatives = results.Where(r => r.Case.Negative).ToList();
        sb.AppendLine(CultureInfo.InvariantCulture, $"| Negatives with no change | {Pct(negatives.Count(r => !r.Changed), negatives.Count)} |");
        foreach (var tag in results.SelectMany(r => r.Case.Tags).Distinct().Order(StringComparer.Ordinal))
        {
            sb.AppendLine(Line($"`{tag}`", results.Where(r => r.Case.Has(tag)).ToList()));
        }

        var ms = results.Select(r => r.Milliseconds).Order().ToList();
        if (ms.Count > 0)
        {
            sb.AppendLine().AppendLine(CultureInfo.InvariantCulture,
                $"Latency per call (API, without transcription): p50 {ms[ms.Count / 2]:0} ms, p95 {ms[(int)(ms.Count * 0.95)]:0} ms. "
                + $"The model's reading was used for {results.Count(r => r.Extractor == ExtractorKind.Model)} of {results.Count}.");
        }

        if (footer is not null)
        {
            sb.AppendLine().AppendLine(footer);
        }

        sb.AppendLine().AppendLine("## Failing cases").AppendLine().AppendLine("| Id | Said | Expected | Got |").AppendLine("|---|---|---|---|");
        foreach (var r in results.Where(r => !r.Pass))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"| {r.Case.Id} | {r.Case.Said.Replace("|", "/")} | {Expected(r.Case.Expect)} | {r.Got.Replace("|", "/")} |");
        }

        return sb.ToString();
    }

    private static string Expected(VoiceExpect e) => e.Kind switch
    {
        "none" => "none",
        "navigate" => $"go {e.View} {e.Issue ?? e.Project} {e.Assignee} {e.Sprint}".TrimEnd(),
        _ => string.Join("; ", e.Ops!.Select(o => $"{o.Op} {o.Issue ?? o.Project ?? "?" + string.Join(',', o.Candidates ?? [])} {o.Value}")),
    };

    private static async Task Ok(HttpResponseMessage response, CancellationToken ct) =>
        ((int)response.StatusCode).ShouldBeLessThan(300, await response.Content.ReadAsStringAsync(ct));

    private static async Task<T> Read<T>(HttpResponseMessage response, CancellationToken ct)
    {
        await Ok(response, ct);
        return (await response.Content.ReadFromJsonAsync<T>(Json.Options, ct))!;
    }
}
