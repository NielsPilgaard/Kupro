using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Kupro.Api.Data;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Attachments;
using Kupro.Api.Features.Comments;
using Kupro.Api.Features.Feedback;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Plan;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Sprints;
using Kupro.Api.Features.Time;
using Kupro.Api.Features.Tokens;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Kupro.Tests.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Kupro.Tests.Features;

/// <summary>Task 060: deleting an issue for good, what goes with it, and what refuses it.</summary>
[Collection(nameof(StorageTests))]
public sealed class IssueDeleteTests(PostgresFixture postgres, StorageFixture storage)
    : ApiTestBase(postgres, storage.Settings), IClassFixture<StorageFixture>
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    private HttpClient _owner = null!;
    private TestUser _ownerUser = null!;
    private WorkspaceSummary _workspace = null!;
    private string Ws => $"/api/v1/workspaces/{_workspace.Slug}";

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        (_owner, _workspace, _ownerUser) = await NewWorkspaceAsync();
        await ReadAsync<ProjectResponse>(await _owner.PostAsJsonAsync($"{Ws}/projects", new CreateProjectRequest("KUP", "Kupro"), Json.Options, Ct),
            HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_member_deletes_their_own_issue_and_it_is_gone_everywhere()
    {
        var (member, _) = await JoinAsync(WorkspaceRole.Member);
        await CreateAsync(member, new("KUP", "Tpyo"));

        (await member.DeleteAsync($"{Ws}/issues/kup-1", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await GetAsync<IssuePage>(_owner, $"{Ws}/issues")).Items.ShouldBeEmpty();
        (await GetAsync<IssuePage>(_owner, $"{Ws}/issues?q=Tpyo")).Items.ShouldBeEmpty();
        await ShouldBeProblemAsync(await member.DeleteAsync($"{Ws}/issues/KUP-1", Ct), HttpStatusCode.NotFound, "issue_not_found");
    }

    [Fact]
    public async Task A_deleted_key_says_who_deleted_it_and_when_but_not_its_title_and_is_never_used_again()
    {
        await CreateAsync(_owner, new("KUP", "Fire Jonas", Description: "Because of the salary"));
        await DeleteAsync(_owner, "KUP-1");

        var response = await _owner.GetAsync($"{Ws}/issues/KUP-1", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var body = await response.Content.ReadAsStringAsync(Ct);
        body.ShouldNotContain("Jonas");
        body.ShouldNotContain("salary");
        var problem = JsonElement.Parse(body);
        problem.GetProperty("code").GetString().ShouldBe("issue_not_found");
        var me = await GetAsync<List<MemberResponse>>(_owner, $"{Ws}/members");
        problem.GetProperty("detail").GetString()!.ShouldStartWith($"KUP-1 was deleted by {me.Single().Name} on 20");
        var deletion = problem.GetProperty("deletion").Deserialize<IssueDeletionTrace>(Json.Options)!;
        (deletion.Key, deletion.By.Id, deletion.Via).ShouldBe(("KUP-1", me.Single().Id, Surface.Api));

        await InDbAsync(async db =>
        {
            var trace = JsonSerializer.Serialize(await db.IssueDeletions.SingleAsync(Ct));
            trace.ShouldNotContain("Jonas");
            trace.ShouldNotContain("salary");
        });
        (await CreateAsync(_owner, new("KUP", "Next"))).Key.ShouldBe("KUP-2");
    }

    [Fact]
    public async Task Sub_issues_go_only_when_asked_for_and_all_or_nothing()
    {
        await TreeAsync(_owner);

        (await CheckAsync(_owner, "KUP-1")).SubIssues.ShouldBe(2);
        await ShouldBeProblemAsync(await _owner.DeleteAsync($"{Ws}/issues/KUP-1", Ct), HttpStatusCode.Conflict, "issue_has_sub_issues");
        (await KeysAsync()).ShouldBe(["KUP-1", "KUP-2", "KUP-3"]);

        await DeleteAsync(_owner, "KUP-1", withSubIssues: true);

        (await KeysAsync()).ShouldBeEmpty();
        await InDbAsync(async db => (await db.IssueDeletions.Select(d => d.Key).OrderBy(k => k).ToListAsync(Ct)).ShouldBe(["KUP-1", "KUP-2", "KUP-3"]));
    }

    [Fact]
    public async Task Members_delete_only_what_they_created_and_owners_anything()
    {
        var (member, _) = await JoinAsync(WorkspaceRole.Member);
        var (guest, _) = await JoinAsync(WorkspaceRole.Guest);
        await CreateAsync(_owner, new("KUP", "The owner's"));
        await CreateAsync(member, new("KUP", "The member's", Type: IssueType.Epic));
        await CreateAsync(_owner, new("KUP", "The owner's, under it", Parent: "KUP-2"));

        await ShouldBeProblemAsync(await member.DeleteAsync($"{Ws}/issues/KUP-1", Ct), HttpStatusCode.Forbidden, "not_issue_creator");
        await ShouldBeProblemAsync(await member.DeleteAsync($"{Ws}/issues/KUP-2?withSubIssues=true", Ct), HttpStatusCode.Forbidden, "not_issue_creator");
        (await guest.DeleteAsync($"{Ws}/issues/KUP-1", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await CheckAsync(member, "KUP-2")).Blockers.ShouldBe([new DeletionBlocker(DeletionBlockerKind.NotCreator, "KUP-3")]);
        (await KeysAsync()).Count.ShouldBe(3);

        await DeleteAsync(_owner, "KUP-2", withSubIssues: true);
        (await KeysAsync()).ShouldBe(["KUP-1"]);
    }

    [Fact]
    public async Task An_agent_deletes_only_its_own_issues_and_its_member_deletes_them_too()
    {
        var (member, _) = await JoinAsync(WorkspaceRole.Member);
        var agent = await AgentAsync(member, "member-bot");
        var other = await AgentAsync(_owner, "owner-bot");
        await CreateAsync(member, new("KUP", "The member's"));
        await CreateAsync(agent, new("KUP", "The agent's"));
        await CreateAsync(agent, new("KUP", "Another of the agent's"));
        await CreateAsync(other, new("KUP", "Another agent's"));

        await ShouldBeProblemAsync(await agent.DeleteAsync($"{Ws}/issues/KUP-1", Ct), HttpStatusCode.Forbidden, "not_issue_creator");
        // An Owner's agent is still an agent.
        await ShouldBeProblemAsync(await other.DeleteAsync($"{Ws}/issues/KUP-2", Ct), HttpStatusCode.Forbidden, "not_issue_creator");
        await ShouldBeProblemAsync(await member.DeleteAsync($"{Ws}/issues/KUP-4", Ct), HttpStatusCode.Forbidden, "not_issue_creator");

        await DeleteAsync(agent, "KUP-2");
        await DeleteAsync(member, "KUP-3");
        (await KeysAsync()).ShouldBe(["KUP-1", "KUP-4"]);
    }

    [Fact]
    public async Task Another_workspaces_issue_is_not_found_and_neither_is_its_trace()
    {
        await CreateAsync(_owner, new("KUP", "Ours"));
        var (stranger, theirs, _) = await NewWorkspaceAsync("Other");
        var there = $"/api/v1/workspaces/{theirs.Slug}/issues/KUP-1";

        await ShouldBeProblemAsync(await stranger.DeleteAsync(there, Ct), HttpStatusCode.NotFound, "issue_not_found");
        await ShouldBeProblemAsync(await stranger.GetAsync($"{there}/deletion", Ct), HttpStatusCode.NotFound, "issue_not_found");
        (await stranger.DeleteAsync($"{Ws}/issues/KUP-1", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await KeysAsync()).ShouldBe(["KUP-1"]);

        await DeleteAsync(_owner, "KUP-1");
        (await (await stranger.GetAsync(there, Ct)).Content.ReadAsStringAsync(Ct)).ShouldNotContain("deleted");
    }

    [Fact]
    public async Task Logged_time_refuses_the_delete_also_after_the_entry_is_deleted_and_under_a_parent()
    {
        await TurnOnTimeAsync();
        await TreeAsync(_owner);
        var entry = await ReadAsync<TimeEntryResponse>(await LogAsync("KUP-3"), HttpStatusCode.Created);

        await ShouldBeProblemAsync(await _owner.DeleteAsync($"{Ws}/issues/KUP-3", Ct), HttpStatusCode.Conflict, "issue_has_time");
        (await _owner.DeleteAsync($"{Ws}/time/{entry.Id}", Ct)).EnsureSuccessStatusCode();

        var refused = await _owner.DeleteAsync($"{Ws}/issues/KUP-1?withSubIssues=true", Ct);
        (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("KUP-3");
        await ShouldBeProblemAsync(refused, HttpStatusCode.Conflict, "issue_has_time");
        (await CheckAsync(_owner, "KUP-1")).Blockers.ShouldBe([new DeletionBlocker(DeletionBlockerKind.Time, "KUP-3")]);
        (await KeysAsync()).Count.ShouldBe(3);
    }

    [Fact]
    public async Task Time_logged_during_the_delete_wins()
    {
        await CreateAsync(_owner, new("KUP", "Busy"));

        var response = await DuringAsync(async db =>
        {
            var issue = await db.Issues.SingleAsync(Ct);
            db.TimeEntries.Add(new TimeEntry
            {
                Id = Guid.CreateVersion7(),
                WorkspaceId = _workspace.Id,
                MemberId = issue.CreatedById,
                IssueId = issue.Id,
                Date = new DateOnly(2026, 11, 2),
                Minutes = 30,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
        }, () => _owner.DeleteAsync($"{Ws}/issues/KUP-1", Ct));

        await ShouldBeProblemAsync(response, HttpStatusCode.Conflict, "issue_has_time");
        (await KeysAsync()).ShouldBe(["KUP-1"]);
    }

    [Fact]
    public async Task Logging_time_on_an_issue_that_is_just_being_deleted_finds_no_issue()
    {
        await TurnOnTimeAsync();
        await CreateAsync(_owner, new("KUP", "Going"));

        var response = await DuringAsync(db => db.Issues.ExecuteDeleteAsync(Ct), () => LogAsync("KUP-1"));

        await ShouldBeProblemAsync(response, HttpStatusCode.NotFound, "issue_not_found");
    }

    [Fact]
    public async Task A_sub_issue_added_during_the_delete_stops_it()
    {
        await CreateAsync(_owner, new("KUP", "Epic", Type: IssueType.Epic));
        await CreateAsync(_owner, new("KUP", "Joins"));

        var response = await DuringAsync(async db =>
        {
            var epic = await db.Issues.Where(i => i.Key == "KUP-1").Select(i => i.Id).SingleAsync(Ct);
            await db.Issues.Where(i => i.Key == "KUP-2").ExecuteUpdateAsync(s => s.SetProperty(i => i.ParentId, epic), Ct);
        }, () => _owner.DeleteAsync($"{Ws}/issues/KUP-1?withSubIssues=true", Ct));

        await ShouldBeProblemAsync(response, HttpStatusCode.Conflict, "issue_conflict");
        (await KeysAsync()).Count.ShouldBe(2);
    }

    [Theory]
    [InlineData("comments", HttpStatusCode.NotFound, "issue_not_found")]
    [InlineData("attachments", HttpStatusCode.NotFound, "issue_not_found")]
    [InlineData("relations", HttpStatusCode.NotFound, "issue_not_found")]
    [InlineData("sub-issue", HttpStatusCode.BadRequest, "invalid_parent")]
    [InlineData("parent", HttpStatusCode.BadRequest, "invalid_parent")]
    public async Task Writing_to_an_issue_that_is_just_being_deleted_finds_no_issue(string write, HttpStatusCode status, string code)
    {
        await CreateAsync(_owner, new("KUP", "Going", Type: IssueType.Epic));
        await CreateAsync(_owner, new("KUP", "Stays", Type: IssueType.Feature));

        var response = await DuringAsync(db => db.Issues.Where(i => i.Key == "KUP-1").ExecuteDeleteAsync(Ct), () => write switch
        {
            "comments" => _owner.PostAsJsonAsync($"{Ws}/issues/KUP-1/comments", new CommentRequest("Late"), Json.Options, Ct),
            "attachments" => _owner.PostAsJsonAsync($"{Ws}/attachments", new CreateAttachmentRequest("a.png", "image/png", 12, "KUP-1"), Json.Options, Ct),
            "relations" => _owner.PostAsJsonAsync($"{Ws}/issues/KUP-2/relations", new AddRelationRequest(RelationKind.Blocks, "KUP-1"), Json.Options, Ct),
            "sub-issue" => _owner.PostAsJsonAsync($"{Ws}/issues", new CreateIssueRequest("KUP", "Late", Type: IssueType.Feature, Parent: "KUP-1"), Json.Options, Ct),
            _ => _owner.PatchAsJsonAsync($"{Ws}/issues/KUP-2", new UpdateIssueRequest(Parent: "KUP-1"), Json.Options, Ct),
        });

        await ShouldBeProblemAsync(response, status, code);
        (await KeysAsync()).ShouldBe(["KUP-2"]);
    }

    [Fact]
    public async Task A_new_project_with_a_removed_projects_key_starts_after_its_deleted_issues()
    {
        await CreateAsync(_owner, new("KUP", "One"));
        await CreateAsync(_owner, new("KUP", "Two"));
        await DeleteAsync(_owner, "KUP-2");
        await DeleteAsync(_owner, "KUP-1");
        // What undoing an import does with a project it emptied.
        await InDbAsync(db => db.Projects.ExecuteDeleteAsync(Ct));
        await ReadAsync<ProjectResponse>(await _owner.PostAsJsonAsync($"{Ws}/projects", new CreateProjectRequest("KUP", "Again"), Json.Options, Ct), HttpStatusCode.Created);

        (await CreateAsync(_owner, new("KUP", "Three"))).Key.ShouldBe("KUP-3");
    }

    [Fact]
    public async Task Sub_issues_that_are_not_the_ones_the_caller_was_shown_stop_the_delete()
    {
        await TreeAsync(_owner);
        var shown = await CheckAsync(_owner, "KUP-1");
        // One out and one in: the count is the same.
        await DeleteAsync(_owner, "KUP-3");
        await CreateAsync(_owner, new("KUP", "New", Parent: "KUP-2"));
        string Url(string version) => $"{Ws}/issues/KUP-1?withSubIssues=true&version={version}";

        await ShouldBeProblemAsync(await _owner.DeleteAsync(Url(shown.Version), Ct), HttpStatusCode.Conflict, "issue_conflict");
        (await KeysAsync()).Count.ShouldBe(3);

        (await _owner.DeleteAsync(Url((await CheckAsync(_owner, "KUP-1")).Version), Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await KeysAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Into_and_out_of_a_sprint_during_the_delete_stops_it()
    {
        await CreateAsync(_owner, new("KUP", "Passed through", Effort: 3));
        var sprint = await StartedSprintAsync();

        var response = await DuringAsync(async db =>
        {
            var issue = await db.Issues.SingleAsync(Ct);
            issue.UpdatedAt = DateTimeOffset.UtcNow;
            foreach (var kind in new[] { LedgerKind.Added, LedgerKind.Removed })
            {
                db.SprintLedger.Add(new SprintLedgerEntry
                {
                    Id = Guid.CreateVersion7(),
                    WorkspaceId = _workspace.Id,
                    SprintId = sprint.Id,
                    IssueId = issue.Id,
                    Kind = kind,
                    At = DateTimeOffset.UtcNow,
                });
            }

            await db.SaveChangesAsync(Ct);
        }, () => _owner.DeleteAsync($"{Ws}/issues/KUP-1", Ct));

        await ShouldBeProblemAsync(response, HttpStatusCode.Conflict, "issue_conflict");
    }

    [Fact]
    public async Task A_connection_lost_after_the_commit_still_deletes_the_files_and_answers_yes()
    {
        await CreateAsync(_owner, new("KUP", "With a file"));
        var file = await UploadAsync("KUP-1");
        await using var app = Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.ConfigureDbContext<KuproDbContext>(o => o.AddInterceptors(new LoseTheFirstAnswer()))));
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", KuproApiFactory.CreateJwt(_ownerUser));

        (await client.DeleteAsync($"{Ws}/issues/KUP-1", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await StoredAsync(file)).ShouldBeFalse();
        await InDbAsync(async db => (await db.IssueDeletions.CountAsync(Ct)).ShouldBe(1));
    }

    /// <summary>Commits the first delete, and then fails as if the answer never came.</summary>
    private sealed class LoseTheFirstAnswer : DbTransactionInterceptor
    {
        private int _lost;

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) =>
            eventData.Context!.ChangeTracker.Entries<IssueDeletion>().Any() && Interlocked.Exchange(ref _lost, 1) == 0
                ? throw new TimeoutException("The connection was lost.")
                : Task.CompletedTask;
    }

    /// <summary>Sends the request while <paramref name="write"/> is done but not committed; it has to wait for the commit.</summary>
    private async Task<HttpResponseMessage> DuringAsync(Func<KuproDbContext, Task> write, Func<Task<HttpResponseMessage>> send)
    {
        HttpResponseMessage? response = null;
        await InDbAsync(db => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            await write(db);
            var sending = send();
            await Task.Delay(300, Ct);
            sending.IsCompleted.ShouldBeFalse("the request waits for the write");
            await transaction.CommitAsync(Ct);
            response = await sending;
        }));
        return response!;
    }

    [Fact]
    public async Task A_closed_sprint_refuses_the_delete_and_keeps_its_report()
    {
        var sprint = await StartedSprintAsync();
        await CreateAsync(_owner, new("KUP", "Done in it", State: IssueState.Todo, Effort: 5, Sprint: "active"));
        await CreateAsync(_owner, new("KUP", "Left it before it closed", State: IssueState.Todo, Effort: 3, Sprint: "active"));
        await CreateAsync(_owner, new("KUP", "Deleted while it ran", State: IssueState.Todo, Effort: 2, Sprint: "active"));
        await UpdateAsync("KUP-1", new UpdateIssueRequest(State: IssueState.Done));
        await UpdateAsync("KUP-2", new UpdateIssueRequest(Clear: [IssueField.Sprint]));
        await DeleteAsync(_owner, "KUP-3");
        await ReadAsync<CloseSprintResponse>(await _owner.PostAsJsonAsync($"{Ws}/sprints/{sprint.Id}/close",
            new CloseSprintRequest(UnfinishedDestination.Backlog), Json.Options, Ct));
        await CreateAsync(_owner, new("KUP", "Never in it"));
        var before = await ReportAsync(sprint.Id);

        foreach (var key in new[] { "KUP-1", "KUP-2" })
        {
            await ShouldBeProblemAsync(await _owner.DeleteAsync($"{Ws}/issues/{key}", Ct), HttpStatusCode.Conflict, "issue_in_closed_sprint");
            (await CheckAsync(_owner, key)).Blockers.ShouldBe([new DeletionBlocker(DeletionBlockerKind.ClosedSprint, key)]);
        }

        await DeleteAsync(_owner, "KUP-4");
        (await ReportAsync(sprint.Id)).ShouldBe(before);
    }

    [Fact]
    public async Task An_active_sprint_counts_as_if_the_issue_had_never_been_in_it()
    {
        var sprint = await StartedSprintAsync();
        await CreateAsync(_owner, new("KUP", "Stays", State: IssueState.Todo, Effort: 5, Sprint: "active"));
        var before = await GetAsync<SprintReview>(_owner, $"{Ws}/sprints/{sprint.Id}/review");
        await CreateAsync(_owner, new("KUP", "Goes", State: IssueState.Todo, Effort: 3, Sprint: "active"));
        await UpdateAsync("KUP-2", new UpdateIssueRequest(Effort: 8));
        (await GetAsync<SprintReview>(_owner, $"{Ws}/sprints/{sprint.Id}/review")).Summary.ShouldNotBe(before.Summary);

        await DeleteAsync(_owner, "KUP-2");

        var after = await GetAsync<SprintReview>(_owner, $"{Ws}/sprints/{sprint.Id}/review");
        after.Summary.ShouldBe(before.Summary);
        after.Unfinished.ShouldHaveSingleItem().Key.ShouldBe("KUP-1");
    }

    [Fact]
    public async Task Everything_on_the_issue_goes_and_the_rest_stays()
    {
        await TreeAsync(_owner);
        await CreateAsync(_owner, new("KUP", "Outside", Labels: ["shared"]));
        await UpdateAsync("KUP-3", new UpdateIssueRequest(AddLabels: ["shared"], Effort: 4));
        foreach (var key in new[] { "KUP-3", "KUP-4" })
        {
            await ReadAsync<CommentResponse>(await _owner.PostAsJsonAsync($"{Ws}/issues/{key}/comments", new CommentRequest("Hi"), Json.Options, Ct),
                HttpStatusCode.Created);
        }

        (await _owner.PostAsJsonAsync($"{Ws}/issues/KUP-4/relations", new AddRelationRequest(RelationKind.Blocks, "KUP-3"), Json.Options, Ct)).EnsureSuccessStatusCode();
        await UploadAsync("KUP-3");
        await UploadAsync("KUP-4");
        var check = await CheckAsync(_owner, "KUP-1");
        (check.SubIssues, check.Comments, check.Files, check.BlockerCount).ShouldBe((2, 1, 1, 0));

        await DeleteAsync(_owner, "KUP-1", withSubIssues: true);

        await InDbAsync(async db =>
        {
            var left = await db.Issues.Select(i => i.Id).SingleAsync(Ct);
            (await db.Comments.Select(c => c.IssueId).ToListAsync(Ct)).ShouldBe([left]);
            (await db.Activity.Select(a => a.IssueId).Distinct().ToListAsync(Ct)).ShouldBe([left]);
            (await db.IssueLabels.Select(l => l.IssueId).ToListAsync(Ct)).ShouldBe([left]);
            (await db.Attachments.Select(a => a.IssueId).ToListAsync(Ct)).ShouldBe([left]);
            (await db.IssueRelations.CountAsync(Ct)).ShouldBe(0);
            (await db.Labels.CountAsync(Ct)).ShouldBe(1);
        });
        (await GetAsync<IssueDetail>(_owner, $"{Ws}/issues/KUP-4")).Relations.ShouldBeEmpty();
        (await GetAsync<PlanResponse>(_owner, $"{Ws}/plan")).Dependencies.ShouldBeEmpty();
    }

    [Fact]
    public async Task Its_files_leave_storage_also_ones_pasted_before_it_existed()
    {
        await CreateAsync(_owner, new("KUP", "With a file"));
        var attached = await UploadAsync("KUP-1");
        var pasted = await UploadAsync(null);
        var shared = await UploadAsync(null);
        await UpdateAsync("KUP-1", new UpdateIssueRequest(Description: $"![a](attachment:{pasted}) ![b](attachment:{shared})"));
        await CreateAsync(_owner, new("KUP", "Shows one of them", Description: $"![b](attachment:{shared.ToString().ToUpperInvariant()})"));

        (await CheckAsync(_owner, "KUP-1")).Files.ShouldBe(2, "the attached and the pasted one, not the shared one");
        await DeleteAsync(_owner, "KUP-1");

        (await StoredAsync(attached)).ShouldBeFalse();
        (await StoredAsync(pasted)).ShouldBeFalse();
        (await StoredAsync(shared)).ShouldBeTrue("another issue shows it");
        (await _owner.GetAsync($"{Ws}/attachments/{pasted}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_file_only_an_old_text_without_a_writer_shows_goes_too()
    {
        var pasted = await UploadAsync(null);
        await CreateAsync(_owner, new("KUP", "Pasted into", Description: $"![a](attachment:{pasted})"));
        await InDbAsync(db => db.Issues.ExecuteUpdateAsync(s => s.SetProperty(i => i.DescriptionById, (Guid?)null), Ct));
        await UpdateAsync("KUP-1", new UpdateIssueRequest(Description: "No picture"));

        await DeleteAsync(_owner, "KUP-1");

        (await StoredAsync(pasted)).ShouldBeFalse();
    }

    [Fact]
    public async Task Naming_someone_elses_loose_file_does_not_delete_it()
    {
        var (member, _) = await JoinAsync(WorkspaceRole.Member);
        var loose = await UploadAsync(null);
        await CreateAsync(member, new("KUP", "Not my file", Description: $"![x](attachment:{loose})"));

        await DeleteAsync(member, "KUP-1");

        (await StoredAsync(loose)).ShouldBeTrue();
    }

    [Fact]
    public async Task Storage_that_refuses_does_not_fail_the_delete()
    {
        await CreateAsync(_owner, new("KUP", "With a file"));
        var file = await UploadAsync("KUP-1");
        await using var app = Factory.WithWebHostBuilder(b => b.UseSetting("Storage:SecretKey", "wrong"));
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", KuproApiFactory.CreateJwt(_ownerUser));

        (await client.DeleteAsync($"{Ws}/issues/KUP-1", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await KeysAsync()).ShouldBeEmpty();
        (await StoredAsync(file)).ShouldBeTrue();
    }

    [Fact]
    public async Task A_feedback_report_goes_with_its_issue_raw_screenshot_and_all()
    {
        var key = await ReadAsync<FeedbackKeyResponse>(await _owner.PostAsJsonAsync($"{Ws}/feedback/keys",
            new CreateFeedbackKeyRequest("Shop", "KUP", ["https://shop.example.com"]), Json.Options, Ct), HttpStatusCode.Created);
        using var site = Factory.CreateClient();
        using var report = new HttpRequestMessage(HttpMethod.Post, "/api/v1/feedback")
        {
            Content = JsonContent.Create(new FeedbackRequest("Broken\nMail jane@example.com", Screenshot: new FeedbackScreenshot("image/png", Png, Png),
                Reporter: new FeedbackReporter("u-42", "Jane", "jane@example.com")), options: Json.Options),
            Headers = { { FeedbackIntakeService.KeyHeader, key.Key }, { "Origin", "https://shop.example.com" } },
        };
        (await site.SendAsync(report, Ct)).StatusCode.ShouldBe(HttpStatusCode.Created);
        List<Guid> files = [];
        await InDbAsync(async db => files = await db.Attachments.Select(a => a.Id).ToListAsync(Ct));
        files.Count.ShouldBe(2);
        var (member, _) = await JoinAsync(WorkspaceRole.Member);
        (await CheckAsync(member, "KUP-1")).Files.ShouldBe(1, "a Member isn't told of the unmasked one");
        (await CheckAsync(_owner, "KUP-1")).Files.ShouldBe(2);

        await DeleteAsync(_owner, "KUP-1");

        await InDbAsync(async db =>
        {
            (await db.FeedbackReports.CountAsync(Ct)).ShouldBe(0);
            (await db.Attachments.CountAsync(Ct)).ShouldBe(0);
        });
        foreach (var file in files)
        {
            (await StoredAsync(file)).ShouldBeFalse();
        }
    }

    [Theory]
    [InlineData(WorkspaceRole.Member, false, "me", null, true)]
    [InlineData(WorkspaceRole.Member, false, "other", null, false)]
    [InlineData(WorkspaceRole.Owner, false, "other", null, true)]
    [InlineData(WorkspaceRole.Member, false, "agent", "me", true)]
    [InlineData(WorkspaceRole.Member, false, "agent", "other", false)]
    [InlineData(WorkspaceRole.Owner, true, "other", null, false)]
    [InlineData(WorkspaceRole.Member, true, "agent", "me", false)]
    [InlineData(WorkspaceRole.Member, true, "me", "me", true)]
    [InlineData(WorkspaceRole.Guest, false, "me", null, false)] // Created it as a Member, and is a Guest now.
    [InlineData(WorkspaceRole.Guest, false, "agent", "me", false)]
    public void Who_may_delete(WorkspaceRole role, bool isAgent, string creator, string? agentOwner, bool may)
    {
        var ids = new[] { "me", "other", "agent" }.ToDictionary(n => n, _ => Guid.NewGuid());
        Guid? IdOf(string? name) => name is null ? null : ids[name];

        IssueDeletionRules.MayDelete(new Deleter(ids["me"], ids["me"], role, isAgent), new IssueOrigin(ids[creator], IdOf(agentOwner))).ShouldBe(may);
    }

    /// <summary>KUP-1 epic, KUP-2 feature, KUP-3 task.</summary>
    private async Task TreeAsync(HttpClient client)
    {
        await CreateAsync(client, new("KUP", "Epic", Type: IssueType.Epic));
        await CreateAsync(client, new("KUP", "Feature", Type: IssueType.Feature, Parent: "KUP-1"));
        await CreateAsync(client, new("KUP", "Task", Parent: "KUP-2"));
    }

    private async Task<IssueDetail> CreateAsync(HttpClient client, CreateIssueRequest request) =>
        await ReadAsync<IssueDetail>(await client.PostAsJsonAsync($"{Ws}/issues", request, Json.Options, Ct), HttpStatusCode.Created);

    private async Task UpdateAsync(string key, UpdateIssueRequest request) =>
        await ReadAsync<IssueDetail>(await _owner.PatchAsJsonAsync($"{Ws}/issues/{key}", request, Json.Options, Ct));

    private async Task DeleteAsync(HttpClient client, string key, bool withSubIssues = false)
    {
        var response = await client.DeleteAsync($"{Ws}/issues/{key}?withSubIssues={withSubIssues}", Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
    }

    private Task<IssueDeletionCheck> CheckAsync(HttpClient client, string key) => GetAsync<IssueDeletionCheck>(client, $"{Ws}/issues/{key}/deletion");

    private async Task<List<string>> KeysAsync() =>
        [.. (await GetAsync<IssuePage>(_owner, $"{Ws}/issues")).Items.Select(i => i.Key).Order(StringComparer.Ordinal)];

    private async Task<SprintResponse> StartedSprintAsync()
    {
        var sprint = await ReadAsync<SprintResponse>(await _owner.PostAsJsonAsync($"{Ws}/sprints",
            new CreateSprintRequest("KUP", "One", new DateOnly(2027, 1, 4), new DateOnly(2027, 1, 15)), Json.Options, Ct), HttpStatusCode.Created);
        return await ReadAsync<SprintResponse>(await _owner.PostAsync($"{Ws}/sprints/{sprint.Id}/start", null, Ct));
    }

    private async Task<string> ReportAsync(Guid sprint) =>
        await _owner.GetStringAsync($"{Ws}/sprints/{sprint}/review", Ct) + await _owner.GetStringAsync($"{Ws}/sprints/{sprint}/burndown", Ct);

    private async Task TurnOnTimeAsync() =>
        (await _owner.PatchAsJsonAsync(Ws, new UpdateWorkspaceRequest(TimeRegistration: true), Json.Options, Ct)).EnsureSuccessStatusCode();

    private Task<HttpResponseMessage> LogAsync(string key) => _owner.PostAsJsonAsync($"{Ws}/time", new LogTimeRequest(key, 30), Json.Options, Ct);

    private async Task<Guid> UploadAsync(string? issue)
    {
        var upload = await ReadAsync<AttachmentUpload>(await _owner.PostAsJsonAsync($"{Ws}/attachments",
            new CreateAttachmentRequest("a.png", "image/png", Png.Length, issue), Json.Options, Ct), HttpStatusCode.Created);
        using var http = new HttpClient();
        using var content = new ByteArrayContent(Png);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        (await http.PutAsync(upload.UploadUrl, content, Ct)).EnsureSuccessStatusCode();
        (await _owner.PostAsync($"{Ws}/attachments/{upload.Attachment.Id}/complete", null, Ct)).EnsureSuccessStatusCode();
        return upload.Attachment.Id;
    }

    private async Task<bool> StoredAsync(Guid file)
    {
        var url = await Factory.Services.GetRequiredService<ObjectStorage>()
            .PresignDownloadAsync($"{_workspace.Id}/{file}", "a.png", "image/png", DateTimeOffset.UtcNow.AddMinutes(1));
        using var http = new HttpClient();
        return (await http.GetAsync(url, Ct)).IsSuccessStatusCode;
    }

    private async Task<HttpClient> AgentAsync(HttpClient person, string name) =>
        Factory.CreateBearerClient((await NewTokenAsync(person, new(name, ApiTokenKind.Agent, name, null, _workspace.Slug))).Secret);

    private async Task<(HttpClient Client, Guid MemberId)> JoinAsync(WorkspaceRole role)
    {
        var user = TestUser.New("Joiner");
        var client = Factory.CreateUserClient(user);
        var invited = await ReadAsync<MemberResponse>(await _owner.PostAsJsonAsync($"{Ws}/members",
            new InviteMemberRequest(user.Email, role), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<WorkspaceSummary>(await client.PostAsync($"/api/v1/invites/{invited.Id}/accept", null, Ct));
        return (client, invited.Id);
    }

    private async Task InDbAsync(Func<KuproDbContext, Task> use)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<WorkspaceContext>().SetForSystem(_workspace.Id);
        await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>().CreateDbContextAsync(Ct);
        await use(db);
    }
}
