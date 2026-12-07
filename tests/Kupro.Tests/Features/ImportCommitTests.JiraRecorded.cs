using System.Runtime.CompilerServices;
using System.Text.Json;
using Kupro.Api.Features.Imports;
using Kupro.Api.Features.Issues;
using Kupro.Import;
using Kupro.Import.Jira;
using Kupro.Import.Snapshot;
using Kupro.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Tests.Features;

/// <summary>
/// Task 024 against a real Jira Cloud site: traffic recorded from the sandbox that
/// <c>scripts/import-sandboxes/jira.mjs</c> seeds, KCM (company-managed) and KTM (team-managed), replayed end to end.
/// </summary>
public sealed partial class ImportCommitTests
{
    private const string JiraFixture = "jira-cloud";

    [Fact]
    public async Task A_recorded_jira_cloud_sandbox_imports_with_no_errors_and_the_commit_does_what_the_plan_said()
    {
        var http = RecordedHttp.Load(JiraFixture);
        var clock = new FixedClock(http.Fixture.RecordedAt);
        var connector = new JiraConnector(http.Client(), http.Fixture.Site, "owner@sandbox.example:token", clock);
        connector.Client.Delay = (_, _) => Task.CompletedTask;
        Serve(connector);

        var created = await WithImportsAsync(s => s.CreateAsync(new CreateImportRequest(FakeKind, Token: "good"), Ct));
        var import = created.Value!.Id;
        var description = await connector.DescribeAsync(Ct);
        IReadOnlyList<string> projects = [.. description.Projects.Where(p => p.Key is "KCM" or "KTM").Select(p => p.Id)];
        projects.Count.ShouldBe(2);
        ImportMapping mapping;
        await using (var file = new MemoryStream())
        {
            await connector.WriteSnapshotAsync(file, new ReadScope { Projects = projects }, null, includeFiles: false, clock, Ct);
            file.Position = 0;
            await using var reader = await SnapshotReader.OpenAsync(file, Ct);
            mapping = ImportMappingDefaults.Propose(reader.Header, []);
        }

        mapping = mapping with { Scope = mapping.Scope with { Projects = projects } };
        await WithDbAsync(async db =>
            await db.WorkspaceImports.Where(i => i.Id == import).ExecuteUpdateAsync(s => s.SetProperty(i => i.Mapping, mapping.ToJson()), Ct));

        await TimeRegistrationAsync(true);
        var plan = await DryRunAsync(import);
        var commit = await RunAsync(import, ImportRunKind.Commit);

        commit.State.ShouldBe(ImportRunState.Succeeded, commit.Error);
        http.Misses.ShouldBeEmpty("the connector asked for nothing the sandbox wasn't asked for when recording");
        plan.Create.Count.ShouldBe(13);
        var counts = Counts(commit);
        counts.Issues.ShouldBe(plan.Create.Count);
        counts.Comments.ShouldBe(4);
        counts.TimeEntries.ShouldBe(2, "KCM-3's two hours and KCM-2's half hour");

        // Epic › Story › Sub-task, in both kinds of project.
        (await IssueAsync("KCM-1")).Type.ShouldBe(IssueType.Epic);
        var story = await IssueAsync("KCM-2");
        story.ShouldSatisfyAllConditions(
            i => i.Type.ShouldBe(IssueType.Feature),
            i => i.Parent!.Key.ShouldBe("KCM-1"),
            i => i.State.ShouldBe(IssueState.InProgress),
            i => i.Priority.ShouldBe(IssuePriority.High),
            i => i.Effort.ShouldBe(4m, "the original estimate; points need an hours-per-point factor"),
            i => i.Labels.ShouldBe(["backend", "checkout", "payments"], ignoreOrder: true));
        (await IssueAsync("KCM-3")).Parent!.Key.ShouldBe("KCM-2");
        (await IssueAsync("KTM-2")).Parent!.Key.ShouldBe("KTM-1");
        (await IssueAsync("KTM-3")).Parent!.Key.ShouldBe("KTM-2");
        (await IssueAsync("KTM-5")).State.ShouldBe(IssueState.InReview);

        // The bug went Medium → Highest and on to the next sprint.
        var bug = await IssueAsync("KCM-4");
        bug.Priority.ShouldBe(IssuePriority.Urgent);
        bug.Labels.ShouldContain("bug");
        bug.SprintId.ShouldNotBeNull();
        bug.SprintId.ShouldNotBe(story.SprintId);

        // Real ADF: every known node converts, the unknown one stays as JSON, the inline image (named only by a media ID)
        // is re-hosted, and a link to another issue becomes its key.
        story.Description!.ShouldSatisfyAllConditions(
            d => d.ShouldContain("## Mål", Case.Sensitive),
            d => d.ShouldContain("- [x] Aftale med MobilePay", Case.Sensitive),
            d => d.ShouldContain("> **Warning:** Gebyrer ændres 1. februar.", Case.Sensitive),
            d => d.ShouldContain("| MobilePay | 0,75 % |", Case.Sensitive),
            d => d.ShouldContain("<summary>Baggrund</summary>", Case.Sensitive),
            d => d.ShouldContain("\"type\":\"layoutSection\"", Case.Sensitive));
        var receipt = (await IssueAsync("KCM-7")).Description!;
        receipt.ShouldContain("![kvittering.png](attachment:", Case.Sensitive);
        receipt.ShouldNotContain("atlassian.net/rest", Case.Sensitive);
        receipt.ShouldContain("Se også KCM-2.", Case.Sensitive);
        receipt.ShouldContain("[Kvitteringsdesign](https://example.com/wiki/spaces/PAY/pages/123)", Case.Sensitive);

        // History as Kupro updates, by the person who made the change, when they made it.
        await WithDbAsync(async db =>
        {
            var owner = await db.Members.Where(m => m.DisplayName == "Sandbox Owner").Select(m => m.Id).SingleAsync(Ct);
            var history = await db.Activity.Where(a => a.IssueId == bug.Id && a.Kind == "updated").ToListAsync(Ct);
            history.Select(a => JsonElement.Parse(a.Data!).EnumerateObject().Single().Name).ShouldBe(["priority", "sprint", "sprint"], ignoreOrder: true);
            history.ShouldAllBe(a => a.ActorId == owner && a.CreatedAt < http.Fixture.RecordedAt);
            var updates = await db.Activity.Where(a => a.Kind == "updated").Select(a => a.Data!).ToListAsync(Ct);
            updates.SelectMany(d => JsonElement.Parse(d).EnumerateObject().Select(p => p.Name)).Distinct()
                .ShouldBe(["assignee", "description", "priority", "sprint", "state"], ignoreOrder: true);
            (await db.Activity.Where(a => a.Kind == "source_changed").Select(a => a.Data!).ToListAsync(Ct))
                .Count(d => JsonElement.Parse(d).GetProperty("field").GetString() == "Resolution")
                .ShouldBe(4, "a field Kupro has no counterpart for stays a source change");
            (await db.TimeEntries.Where(e => e.MemberId == owner).SumAsync(e => e.Minutes, Ct)).ShouldBe(150);

            // Links keep their direction: the bug blocks the story.
            var blocks = await db.IssueRelations.Where(r => r.Type == RelationType.Blocks).Select(r => new { r.SourceId, r.TargetId }).ToListAsync(Ct);
            blocks.ShouldContain(new { SourceId = bug.Id, TargetId = story.Id });
            blocks.ShouldNotContain(new { SourceId = story.Id, TargetId = bug.Id });
            (await db.IssueRelations.CountAsync(r => r.Type == RelationType.Duplicates, Ct)).ShouldBe(1);
        });
    }

    /// <summary>
    /// Records <see cref="JiraFixture"/> from the sandbox, scrubbed of its owner. Run by hand after seeding:
    /// <c>dotnet test --project tests/Kupro.Tests -- --filter-method *Record_the_jira_cloud_sandbox --explicit only</c>
    /// with <c>JIRA_SITE</c>, <c>JIRA_EMAIL</c> and <c>JIRA_TOKEN</c> set (see <c>notes/jira-sandbox.env</c>).
    /// </summary>
    [Fact(Explicit = true)]
    public async Task Record_the_jira_cloud_sandbox()
    {
        static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException($"Set {name}.");
        var site = Env("JIRA_SITE").TrimEnd('/');
        var email = Env("JIRA_EMAIL");
        var token = Env("JIRA_TOKEN");

        using var direct = new HttpClient();
        direct.DefaultRequestHeaders.Authorization = new("Basic", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{email}:{token}")));
        using var me = JsonDocument.Parse(await direct.GetStringAsync($"{site}/rest/api/3/myself", Ct));
        var accountId = me.RootElement.GetProperty("accountId").GetString()!;
        var name = me.RootElement.GetProperty("displayName").GetString()!;

        var recorder = new RecordedHttp.Recorder(new HttpClientHandler());
        var connector = new JiraConnector(new HttpClient(recorder), site, $"{email}:{token}");
        var now = TimeProvider.System.GetUtcNow();
        var description = await connector.DescribeAsync(Ct);
        IReadOnlyList<string> projects = [.. description.Projects.Where(p => p.Key is "KCM" or "KTM").Select(p => p.Id)];
        await using (var file = new MemoryStream())
        {
            (await connector.WriteSnapshotAsync(file, new ReadScope { Projects = projects }, null, includeFiles: true, TimeProvider.System, Ct)).ShouldBe(0);
        }

        recorder.Save(Path.Combine(SourceDir(), "Recorded", JiraFixture + ".json"), site, now, new Dictionary<string, string>
        {
            [new Uri(site).Host] = "kupro-sandbox.atlassian.net",
            [email] = "owner@sandbox.example",
            [accountId] = "sandbox-owner",
            [name] = "Sandbox Owner",
        });
    }

    private static string SourceDir([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
