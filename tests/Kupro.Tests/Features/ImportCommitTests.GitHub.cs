using System.Text.Json;
using Kupro.Api.Features.Imports;
using Kupro.Api.Features.Issues;
using Kupro.Import;
using Kupro.Import.GitHub;
using Kupro.Import.Snapshot;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Tests.Features;

/// <summary>
/// A GitHub repository read by the server end to end (task 027): numbers kept, sub-issues fit, close reasons, aliases, and
/// a Projects (v2) board's status, sprint and estimate.
/// </summary>
public sealed partial class ImportCommitTests
{
    [Fact]
    public async Task A_github_import_keeps_issue_numbers_and_answers_to_owner_repo_references()
    {
        var github = GitHubConnectorTests.WithBoard();
        github.Issues["acme/api"].Single(i => (int)i["number"]! == 1)["body"] = "Pay twice: #2, acme/api#3";
        var connector = new GitHubConnector(new HttpClient(github), null, Infrastructure.FakeGitHub.Token);
        connector.Client.Delay = (_, _) => Task.CompletedTask;
        Serve(connector);

        var created = await WithImportsAsync(s => s.CreateAsync(new CreateImportRequest(FakeKind, Token: "good"), Ct));
        var import = created.Value!.Id;
        var stream = new MemoryStream();
        await connector.WriteSnapshotAsync(stream, new ReadScope { Projects = ["100"], Board = "PVT_1" }, null, includeFiles: false, TimeProvider.System, Ct);
        stream.Position = 0;
        ImportMapping mapping;
        int items;
        await using (var reader = await SnapshotReader.OpenAsync(stream, Ct))
        {
            mapping = ImportMappingDefaults.Propose(reader.Header, []);
            items = await reader.ReadItemsAsync(Ct).CountAsync(Ct);
        }

        mapping = mapping with { Scope = mapping.Scope with { Projects = ["100"], Board = "PVT_1" }, HoursPerPoint = 2 };
        await WithDbAsync(async db =>
            await db.WorkspaceImports.Where(i => i.Id == import).ExecuteUpdateAsync(s => s.SetProperty(i => i.Mapping, mapping.ToJson()), Ct));

        await DryRunAsync(import);
        await WithDbAsync(async db =>
        {
            // Task 061 B5: the dry run that read the source says how far it got, for the wizard's progress.
            var dry = await db.ImportRuns.SingleAsync(r => r.ImportId == import && r.Kind == ImportRunKind.DryRun, Ct);
            var counts = JsonSerializer.Deserialize<ImportRunCounts>(dry.Counts!, JsonSerializerOptions.Web)!;
            (counts.Read, counts.ReadFinished).ShouldBe((items, true));
        });
        var commit = await RunAsync(import, ImportRunKind.Commit);
        commit.State.ShouldBe(ImportRunState.Succeeded, commit.Error);

        var feature = await IssueAsync("API-1");
        feature.Type.ShouldBe(IssueType.Feature);
        feature.Description!.ShouldStartWith("Pay twice: API-2, API-3");
        feature.State.ShouldBe(IssueState.InProgress, "its board status");
        feature.Effort.ShouldBe(10, "estimate 5 at 2 hours a point");
        feature.SprintId.ShouldNotBeNull();
        var bug = await IssueAsync("API-2");
        bug.Title.ShouldBe("Pay twice fails");
        bug.Parent!.Key.ShouldBe("API-1");
        bug.State.ShouldBe(IssueState.Done);
        bug.Labels.ShouldContain("bug");
        (await IssueAsync("API-3")).State.ShouldBe(IssueState.Canceled, "closed as not planned");
        (await IssueAsync("API-5")).State.ShouldBe(IssueState.Canceled, "closed as duplicate");
        await WithDbAsync(async db =>
        {
            (await db.Issues.AnyAsync(i => i.Title == "Fix pay", Ct)).ShouldBeFalse("a pull request is not an issue");
            var aliases = await db.IssueAliases.Where(a => a.ImportId == import).Select(a => a.Alias).ToListAsync(Ct);
            aliases.ShouldContain("acme/api#2");
            aliases.ShouldContain("https://github.com/acme/api/issues/2");
        });
    }
}
