using System.Net;
using Kupro.Api.Features.Imports;
using Kupro.Api.Features.Projects;
using Kupro.Import;
using Kupro.Import.GitHub;
using Kupro.Import.Jira;
using Kupro.Import.Snapshot;
using Kupro.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Tests.Features;

/// <summary>Versions with a date become milestones by default (task 084), on the path the wizard takes: describe, propose, plan, commit.</summary>
public sealed partial class ImportCommitTests
{
    [Fact]
    public async Task A_jira_import_with_the_proposed_mapping_makes_its_dated_versions_milestones()
    {
        var jira = JiraConnectorTests.Cloud();
        jira.Now = new DateTimeOffset(2025, 3, 6, 9, 0, 0, TimeSpan.Zero);
        var connector = new JiraConnector(jira.Client(), jira.SiteUrl, FakeJira.CloudToken, new JiraClock(jira));
        connector.Client.Delay = (_, _) => Task.CompletedTask;

        await DatedVersionsBecomeMilestonesAsync(await ConnectAsync(connector), "WEB", "1.0");
    }

    [Fact]
    public async Task A_github_import_with_the_proposed_mapping_makes_its_dated_milestones_milestones()
    {
        var connector = new GitHubConnector(new HttpClient(GitHubConnectorTests.WithBoard()), null, FakeGitHub.Token);
        connector.Client.Delay = (_, _) => Task.CompletedTask;

        await DatedVersionsBecomeMilestonesAsync(await ConnectAsync(connector), "API", "v1.0");
    }

    [Fact]
    public async Task An_uploaded_snapshot_with_the_proposed_mapping_makes_its_dated_versions_milestones()
    {
        var created = await WithImportsAsync(s => s.CreateAsync(new CreateImportRequest(SourceKinds.Linear), Ct));
        created.Error.ShouldBeNull();
        await StoreAsync(created.Value!.Id, WithVersions(), files: false, cursor: null);

        await DatedVersionsBecomeMilestonesAsync(created.Value.Id, "WEB", "1.0");
    }

    [Fact]
    public async Task A_mapping_that_lists_milestones_wins_over_the_dates_and_an_empty_list_makes_none()
    {
        var source = WithVersions();
        source.Records.Add(new SourceVersion { Id = "v3", Project = "p", Name = "2.0", Date = new DateOnly(2025, 6, 1) });
        var mapping = await MappingAsync(source);

        // As every mapping saved before task 084 holds it: a sync adds nothing nobody asked for.
        var import = await AddImportAsync(source, mapping with { MilestoneVersions = [] });
        (await DryRunAsync(import)).Milestones.ShouldBeEmpty();
        Counts(await RunAsync(import, ImportRunKind.Commit)).Milestones.ShouldBe(0);
        (await MilestonesAsync()).ShouldBeEmpty();

        // v2 has no date, so it can't be one even when listed.
        await SaveAsync(mapping with { MilestoneVersions = ["v2", "v3"] });
        await RunAsync(import, ImportRunKind.Commit);
        (await MilestonesAsync()).ShouldBe([("WEB", "2.0", new DateOnly(2025, 6, 1))]);

        // Left out again: the rest of the dated ones join, and the one already made isn't made twice.
        await SaveAsync(mapping);
        (await DryRunAsync(import)).Milestones.ShouldBe([new ImportMilestone("WEB", "1.0", new DateOnly(2025, 4, 1))]);
        await RunAsync(import, ImportRunKind.Commit);
        (await MilestonesAsync()).Select(m => m.Name).ShouldBe(["1.0", "2.0"], ignoreOrder: true);

        Task SaveAsync(ImportMapping changed) => WithDbAsync(async db =>
            await db.WorkspaceImports.Where(i => i.Id == import).ExecuteUpdateAsync(s => s.SetProperty(i => i.Mapping, changed.ToJson()), Ct));
    }

    [Fact]
    public async Task Versions_of_a_project_left_out_make_no_milestones_in_a_project_it_shares()
    {
        var source = new FakeConnector(Description() with
        {
            Projects = [new SourceProject { Id = "p", Key = "WEB", Name = "Web" }, new SourceProject { Id = "q", Key = "APP", Name = "App" }],
        });
        source.Records.AddRange([Item("a"), Item("b", project: "q")]);
        source.Records.Add(new SourceVersion { Id = "v1", Project = "p", Name = "1.0", Date = new DateOnly(2025, 4, 1) });
        source.Records.Add(new SourceVersion { Id = "v9", Project = "q", Name = "App 9", Date = new DateOnly(2025, 5, 1) });
        var mapping = await MappingAsync(source) with
        {
            Projects = new Dictionary<string, ProjectTarget> { ["p"] = new("WEB", "Web"), ["q"] = new("WEB", "Web") },
            Scope = new ImportScope { Projects = ["p"] },
        };

        (await DryRunAsync(await AddImportAsync(source, mapping))).Milestones.Select(m => m.Name).ShouldBe(["1.0"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_sync_that_brings_only_a_new_dated_version_makes_its_milestone_and_counts_as_a_change(bool existing)
    {
        var source = WithVersions();
        var mapping = await MappingAsync(source);
        if (existing)
        {
            await ReadAsync<ProjectResponse>(await _client.PostAsJsonAsync(Url("projects"), new CreateProjectRequest("WEB", "Web"), Json.Options, Ct), HttpStatusCode.Created);
            mapping = mapping with { Projects = new Dictionary<string, ProjectTarget> { ["p"] = new("WEB", "Web", Existing: true) } };
        }

        var import = await ImportedAsync(source, mapping);
        var before = await LastChangeAsync();

        var delta = new FakeConnector(Description() with
        {
            Projects = [new SourceProject { Id = "p", Key = "WEB", Name = "Web" }, new SourceProject { Id = "q", Key = "APP", Name = "App" }],
        });
        delta.Records.Add(new SourceVersion { Id = "v3", Project = "p", Name = "2.0", Date = new DateOnly(2025, 6, 1) });
        delta.Records.Add(new SourceVersion { Id = "v9", Project = "q", Name = "App 9", Date = new DateOnly(2025, 5, 1) });
        await StoreAsync(import, delta, files: false, cursor: "since");

        (await DryRunAsync(import)).Milestones.ShouldBe([new ImportMilestone("WEB", "2.0", new DateOnly(2025, 6, 1))], "no project APP was ever imported");
        Counts(await RunAsync(import, ImportRunKind.Commit)).Milestones.ShouldBe(1);
        (await MilestonesAsync()).Select(m => m.Name).ShouldBe(["1.0", "2.0"], ignoreOrder: true);
        (await LastChangeAsync()).ShouldBeGreaterThan(before, "a new milestone keeps auto-sync on");

        async Task<DateTimeOffset> LastChangeAsync()
        {
            DateTimeOffset? at = null;
            await WithDbAsync(async db => at = await db.WorkspaceImports.Where(i => i.Id == import).Select(i => i.LastChangeAt).SingleAsync(Ct));
            return at.ShouldNotBeNull();
        }
    }

    [Fact]
    public void A_mapping_without_milestone_versions_is_saved_without_the_field_so_an_older_release_can_read_it() =>
        new ImportMapping().ToJson().ShouldNotContain("milestoneVersions");

    [Theory]
    [InlineData("{}", null)]
    [InlineData("""{"milestoneVersions":null}""", null)]
    [InlineData("""{"milestoneVersions":[]}""", "")]
    [InlineData("""{"milestoneVersions":["v1","v2"]}""", "v1,v2")]
    public void The_milestone_versions_survive_saving_and_reading_left_out_empty_or_filled(string json, string? expected)
    {
        var read = ImportMapping.FromJson(ImportMapping.FromJson(json).ToJson()).MilestoneVersions;
        (read is null ? null : string.Join(",", read)).ShouldBe(expected);
    }

    private async Task<Guid> ConnectAsync(ISourceConnector connector)
    {
        Serve(connector);
        var created = await WithImportsAsync(s => s.CreateAsync(new CreateImportRequest(FakeKind, Token: "good"), Ct));
        created.Error.ShouldBeNull();
        return created.Value!.Id;
    }

    private static FakeConnector WithVersions()
    {
        var source = Source(Item("a", key: "WEB-1"));
        source.Records.Add(new SourceVersion { Id = "v1", Project = "p", Name = "1.0", Date = new DateOnly(2025, 4, 1) });
        source.Records.Add(new SourceVersion { Id = "v2", Project = "p", Name = "Someday" });
        return source;
    }

    private async Task DatedVersionsBecomeMilestonesAsync(Guid import, string project, string name)
    {
        // Over HTTP and unchanged, so the proposal goes through the JSON a client reads and sends back.
        var proposed = await GetAsync<ImportMappingResponse>(_client, Url($"imports/{import}/mapping"));
        proposed.Saved.ShouldBeFalse();
        await ReadAsync<ImportMapping>(await _client.PutAsJsonAsync(Url($"imports/{import}/mapping"), proposed.Mapping, Json.Options, Ct));

        var plan = await DryRunAsync(import);
        plan.MilestonesToCreate.ShouldBe(1);
        plan.Milestones.ShouldBe([new ImportMilestone(project, name, new DateOnly(2025, 4, 1))]);
        (await MilestonesAsync()).ShouldBeEmpty("a dry run writes nothing");

        for (var i = 0; i < 2; i++)
        {
            var run = await RunAsync(import, ImportRunKind.Commit);
            run.State.ShouldBe(ImportRunState.Succeeded, run.Error);
            (await MilestonesAsync()).ShouldBe([(project, name, new DateOnly(2025, 4, 1))], "running again makes no duplicates");
        }

        plan = await DryRunAsync(import);
        (plan.MilestonesToCreate, plan.Milestones.Count).ShouldBe((0, 0));
    }

    private async Task<List<(string Project, string Name, DateOnly Date)>> MilestonesAsync()
    {
        List<(string, string, DateOnly)> found = [];
        await WithDbAsync(async db => found = [.. (await db.Milestones
            .Join(db.Projects, m => m.ProjectId, p => p.Id, (m, p) => new { p.Key, m.Name, m.Date }).ToListAsync(Ct)).Select(m => (m.Key, m.Name, m.Date))]);
        return found;
    }
}
