using System.Net;
using Kupro.Api.Data;
using Kupro.Api.Features.Imports;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Sprints;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Kupro.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kupro.Tests.Features;

/// <summary>
/// Task 082: what a heard action means, for meetings and voice alike. Everything is said about project KUP, whose next
/// sprint is "Sprint 2"; OPS has its own, "Ops 2". KUP-4 mentions KUP-99, which doesn't exist.
/// </summary>
public sealed class HeardChangesTests(PostgresFixture postgres) : ApiTestBase(postgres)
{
    private static readonly IReadOnlyList<IssueHint> Titles =
        [new("KUP-1", "Render delivery plan", "todo", null), new("KUP-2", "Login bug on Safari", "todo", null)];

    private WorkspaceSummary _workspace = null!;
    private HeardScope _scope = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        (var client, _workspace, _) = await NewWorkspaceAsync();
        var ws = $"/api/v1/workspaces/{_workspace.Slug}";
        foreach (var (key, name, titles) in new[]
        {
            ("KUP", "Kupro", new[] { "Render delivery plan", "Login bug on Safari", "Login bug on Firefox", "Follow up on KUP-99", "UTF-8 names break the export", "Announce KUP-1 to customers" }),
            ("OPS", "Ops", ["Rotate keys"]),
        })
        {
            await ReadAsync<ProjectResponse>(await client.PostAsJsonAsync($"{ws}/projects", new CreateProjectRequest(key, name), Json.Options, Ct), HttpStatusCode.Created);
            foreach (var title in titles)
            {
                await ReadAsync<IssueDetail>(await client.PostAsJsonAsync($"{ws}/issues", new CreateIssueRequest(key, title, State: IssueState.Todo), Json.Options, Ct),
                    HttpStatusCode.Created);
            }

            await ReadAsync<SprintResponse>(await client.PostAsJsonAsync($"{ws}/sprints",
                new CreateSprintRequest(key, key == "KUP" ? "Sprint 2" : "Ops 2", new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 13)), Json.Options, Ct), HttpStatusCode.Created);
        }

        await InDbAsync(async (_, db) =>
        {
            var project = await db.Projects.SingleAsync(p => p.Key == "KUP", Ct);
            _scope = new HeardScope(project.Id, project.Key, await db.Members.Select(m => m.Id).SingleAsync(Ct));
            return 0;
        });
    }

    [Theory]
    [InlineData(ProposalOperation.State, "KUP-1", "done", "KUP-1", "done", "todo")]
    [InlineData(ProposalOperation.State, "the kup-1 issue", "in progress", "KUP-1", "inProgress", "todo")]
    [InlineData(ProposalOperation.State, "opgave KUP-1", "done", "KUP-1", "done", "todo")]
    [InlineData(ProposalOperation.State, "the delivery plan", "done", "KUP-1", "done", "todo")]
    [InlineData(ProposalOperation.State, "the UTF-8 names", "done", "KUP-5", "done", "todo")]
    [InlineData(ProposalOperation.State, "announce KUP-1 to customers", "done", "KUP-6", "done", "todo")]
    [InlineData(ProposalOperation.Estimate, "KUP-1", "2,5", "KUP-1", "2.5", null)]
    [InlineData(ProposalOperation.Sprint, "KUP-1", "next", "KUP-1", "Sprint 2", null)]
    [InlineData(ProposalOperation.Sprint, "KUP-1", "sprint 2", "KUP-1", "Sprint 2", null)]
    [InlineData(ProposalOperation.Sprint, "OPS-1", "next", "OPS-1", "Ops 2", null)]
    [InlineData(ProposalOperation.Title, "KUP-1", "“Faster  plan”", "KUP-1", "Faster plan", "Render delivery plan")]
    [InlineData(ProposalOperation.Comment, "KUP-1", "Waits for design", "KUP-1", "Waits for design", null)]
    [InlineData(ProposalOperation.CreateIssue, "", "Flaky search test", null, "Flaky search test", null)]
    public async Task A_clear_action_keeps_its_confidence(ProposalOperation operation, string reference, string value, string? issue, string display, string? before)
    {
        var (change, _) = await HearAsync(operation, reference, value);

        (change!.Issue?.Key, change.ValueDisplay, change.BeforeDisplay, change.Confidence).ShouldBe((issue, display, before, 0.95));
        change.Candidates.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(ProposalOperation.State, "KUP-99", "done", HeardNothing.NotFound)]
    [InlineData(ProposalOperation.State, "the KUP-99 issue", "done", HeardNothing.NotFound)]
    [InlineData(ProposalOperation.State, "the follow up on KUP-99", "done", HeardNothing.NotFound)]
    [InlineData(ProposalOperation.State, "KUP-1", "sideways", HeardNothing.NotFound)]
    [InlineData(ProposalOperation.Sprint, "OPS-1", "Sprint 2", HeardNothing.NotFound)]
    [InlineData(ProposalOperation.Sprint, "KUP-1", "Sprint_2", HeardNothing.NotFound)]
    [InlineData(ProposalOperation.Sprint, "KUP-1", "%", HeardNothing.NotFound)]
    [InlineData(ProposalOperation.State, "the kup-99 bug", "done", HeardNothing.NotFound)]
    [InlineData(ProposalOperation.Assignee, "KUP-1", "Nobody Here", HeardNothing.NotFound)]
    [InlineData(ProposalOperation.Title, "KUP-1", "Render delivery plan", HeardNothing.Unchanged)]
    public async Task Nothing_comes_of_what_is_not_here_or_changes_nothing(ProposalOperation operation, string reference, string value, HeardNothing why) =>
        (await HearAsync(operation, reference, value)).ShouldBe((null, why));

    [Fact]
    public async Task Several_matches_are_candidates_and_never_sure()
    {
        var (change, _) = await HearAsync(ProposalOperation.State, "the login bug", "done");

        change!.Issue.ShouldBeNull();
        change.Candidates.Select(c => c.Key).ShouldBe(["KUP-2", "KUP-3"], ignoreOrder: true);
        change.Confidence.ShouldBe(0.5);
    }

    [Theory]
    [InlineData("the billing export")]
    [InlineData("this one")]
    public async Task Words_that_match_no_issue_leave_the_issue_to_a_person(string reference)
    {
        var (change, _) = await HearAsync(ProposalOperation.State, reference, "done");

        (change!.IssueId, change.Candidates.Count, change.Confidence).ShouldBe((null, 0, 0.5));
    }

    [Theory]
    [InlineData("")]
    [InlineData("this one")]
    [InlineData("den her")]
    public async Task This_one_is_the_issue_on_screen(string reference) =>
        (await HearAsync(ProposalOperation.State, reference, "done", _scope with { OnScreen = "OPS-1" })).Change!.Issue!.Key.ShouldBe("OPS-1");

    [Fact]
    public async Task Titles_are_matched_before_searching_only_when_the_scope_has_them()
    {
        // Only Safari's is among the titles, so the login bug is that one.
        (await HearAsync(ProposalOperation.State, "login-fejlen", "done", _scope with { Titles = Titles })).Change!.Issue!.Key.ShouldBe("KUP-2");
        (await HearAsync(ProposalOperation.State, "login-fejlen", "done")).Change!.Issue.ShouldBeNull();
    }

    [Fact]
    public async Task Me_is_the_acting_member()
    {
        var (change, _) = await HearAsync(ProposalOperation.Assignee, "KUP-1", "me");

        (change!.Value, change.Before, change.BeforeDisplay).ShouldBe((_scope.MemberId.ToString(), "none", null));
        change.ValueDisplay.ShouldNotBeNullOrEmpty();
    }

    [Theory]
    [InlineData("PROJ-7", "PROJ-7")]
    [InlineData("PROJ-7", "proj-7")]
    [InlineData("legacy-7", "legacy-7")]
    public async Task An_imported_issue_answers_to_its_old_key(string alias, string said)
    {
        await InDbAsync(async (_, db) =>
        {
            var import = new WorkspaceImport
            {
                Id = Guid.CreateVersion7(),
                WorkspaceId = _workspace.Id,
                SourceKind = "jira",
                CreatedById = _scope.MemberId,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            db.WorkspaceImports.Add(import);
            db.IssueAliases.Add(new IssueAlias
            {
                Id = Guid.CreateVersion7(),
                WorkspaceId = _workspace.Id,
                ImportId = import.Id,
                CreatedAt = import.CreatedAt,
                Alias = alias,
                IssueId = await db.Issues.Where(i => i.Key == "KUP-3").Select(i => i.Id).SingleAsync(Ct),
            });
            return await db.SaveChangesAsync(Ct);
        });

        (await HearAsync(ProposalOperation.State, said, "done")).Change!.Issue!.Key.ShouldBe("KUP-3");
    }

    [Fact]
    public async Task An_issue_in_another_workspace_is_not_found()
    {
        var (client, other, _) = await NewWorkspaceAsync("Other");
        var ws = $"/api/v1/workspaces/{other.Slug}";
        await ReadAsync<ProjectResponse>(await client.PostAsJsonAsync($"{ws}/projects", new CreateProjectRequest("SEC", "Secret"), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<IssueDetail>(await client.PostAsJsonAsync($"{ws}/issues", new CreateIssueRequest("SEC", "Hidden roadmap"), Json.Options, Ct), HttpStatusCode.Created);

        (await HearAsync(ProposalOperation.State, "SEC-1", "done")).ShouldBe((null, HeardNothing.NotFound));
        (await HearAsync(ProposalOperation.State, "the hidden roadmap", "done", _scope with { ProjectId = null, ProjectKey = null }))
            .Change!.Issue.ShouldBeNull();
    }

    private Task<(HeardChange? Change, HeardNothing Why)> HearAsync(ProposalOperation operation, string reference, string value, HeardScope? scope = null) =>
        InDbAsync((services, db) => services.GetRequiredService<HeardChanges>()
            .ResolveAsync(db, new ExtractedAction(operation, reference, value, 0.95, ""), scope ?? _scope, Ct));

    private async Task<T> InDbAsync<T>(Func<IServiceProvider, KuproDbContext, Task<T>> act)
    {
        await using var services = Factory.Services.CreateAsyncScope();
        services.ServiceProvider.GetRequiredService<WorkspaceContext>().SetForSystem(_workspace.Id);
        await using var db = await services.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>().CreateDbContextAsync(Ct);
        return await act(services.ServiceProvider, db);
    }
}
