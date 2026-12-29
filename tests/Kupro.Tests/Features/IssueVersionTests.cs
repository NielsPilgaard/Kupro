using System.Net;
using System.Text.Json;
using Kupro.Api.Data;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Tokens;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Kupro.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kupro.Tests.Features;

/// <summary>Description versions (task 091 part 1).</summary>
public sealed class IssueVersionTests : ApiTestBase
{
    private const string Key = "KUP-1";

    private readonly TestClock _clock;
    private HttpClient _client = null!;
    private WorkspaceSummary _workspace = null!;
    private string Issues => $"/api/v1/workspaces/{_workspace.Slug}/issues";

    public IssueVersionTests(PostgresFixture postgres)
        : this(postgres, new TestClock())
    {
    }

    private IssueVersionTests(PostgresFixture postgres, TestClock clock)
        : base(postgres, clock: clock) => _clock = clock;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        (_client, _workspace, _) = await NewWorkspaceAsync();
        await ReadAsync<ProjectResponse>(await _client.PostAsJsonAsync(
            $"/api/v1/workspaces/{_workspace.Slug}/projects", new CreateProjectRequest("KUP", "Kupro"), Json.Options, Ct),
            HttpStatusCode.Created);
        (await ReadAsync<IssueDetail>(await _client.PostAsJsonAsync(Issues, new CreateIssueRequest("KUP", "Spec", Description: "one\ntwo\nthree"), Json.Options, Ct),
            HttpStatusCode.Created)).Version.ShouldBe(1);
    }

    [Fact]
    public async Task Only_a_changed_description_gets_a_new_version()
    {
        (await SaveAsync(new(State: IssueState.InProgress, Title: "Renamed", Description: "one\ntwo\nthree"))).Version.ShouldBe(1);
        (await SaveAsync(new(Description: "one\n2\nthree"))).Version.ShouldBe(2);
        (await SaveAsync(new(Clear: [IssueField.Description]))).Version.ShouldBe(3);
        (await GetAsync<IssuePage>(_client, Issues)).Items.ShouldHaveSingleItem().Version.ShouldBe(3);
    }

    [Fact]
    public async Task Two_agents_editing_one_version_the_second_gets_409_with_a_diff_and_neither_edit_is_lost()
    {
        using var first = await AgentAsync("first");
        using var second = await AgentAsync("second");
        await SaveAsync(new(Description: "ONE\ntwo\nthree", IfVersion: 1), first);

        var refused = await second.PatchAsJsonAsync($"{Issues}/{Key}", new UpdateIssueRequest(Title: "Not this either", Description: "one\ntwo\nTHREE", IfVersion: 1), Json.Options, Ct);

        await ShouldBeProblemAsync(refused, HttpStatusCode.Conflict, "description_changed");
        using var problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
        var change = problem.RootElement.GetProperty("descriptionChange").Deserialize<DescriptionChange>(Json.Options)!;
        change.ShouldBe(new DescriptionChange(2, 1, "--- KUP-1 version 1\n+++ KUP-1 version 2\n@@ -1,3 +1,3 @@\n-one\n+ONE\n two\n three\n"));
        var untouched = await IssueAsync();
        (untouched.Title, untouched.Description).ShouldBe(("Spec", "ONE\ntwo\nthree"));

        (await SaveAsync(new(Description: "ONE\ntwo\nTHREE", IfVersion: change.Version), second)).Version.ShouldBe(3);
    }

    [Fact]
    public async Task Writes_from_one_version_at_the_same_time_let_exactly_one_through()
    {
        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(n =>
            _client.PatchAsJsonAsync($"{Issues}/{Key}", new UpdateIssueRequest(Description: $"writer {n}", IfVersion: 1), Json.Options, Ct)));

        answers.Count(a => a.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        answers.Count(a => a.StatusCode == HttpStatusCode.Conflict).ShouldBe(5);
        (await IssueAsync()).Version.ShouldBe(2);
    }

    [Fact]
    public async Task A_version_that_does_not_exist_is_refused()
    {
        await ShouldBeProblemAsync(await _client.PatchAsJsonAsync($"{Issues}/{Key}", new UpdateIssueRequest(Description: "x", IfVersion: 9), Json.Options, Ct),
            HttpStatusCode.NotFound, "version_not_found");
        await ShouldBeProblemAsync(await _client.GetAsync($"{Issues}/{Key}/versions/0", Ct), HttpStatusCode.NotFound, "version_not_found");
        await ShouldBeProblemAsync(await _client.GetAsync($"{Issues}/{Key}/versions/2", Ct), HttpStatusCode.NotFound, "version_not_found");
        await ShouldBeProblemAsync(await _client.GetAsync($"{Issues}/{Key}/diff?from=1&to=2", Ct), HttpStatusCode.NotFound, "version_not_found");
        (await _client.GetAsync($"{Issues}/{Key}/diff", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Old_versions_say_who_wrote_them_and_diff_against_any_other()
    {
        using var agent = await AgentAsync("claude");
        await SaveAsync(new(Description: "one\n2\nthree"), agent);
        await SaveAsync(new(Description: "one\n2\n3"));

        var first = await VersionAsync(1);
        (first.Version, first.CurrentVersion, first.Description, first.By!.Name, first.By.Kind).ShouldBe((1, 3, "one\ntwo\nthree", "Test User", MemberKind.Human));
        var second = await VersionAsync(2);
        (second.Description, second.By!.Name, second.By.Kind, second.Via).ShouldBe(("one\n2\nthree", "claude", MemberKind.Agent, Surface.Api));
        (await VersionAsync(3)).Description.ShouldBe("one\n2\n3");

        (await DiffAsync("from=1")).ShouldBe(new IssueDiffResponse(Key, 1, 3, 3, "--- KUP-1 version 1\n+++ KUP-1 version 3\n@@ -1,3 +1,3 @@\n one\n-two\n-three\n+2\n+3\n"));
        (await DiffAsync("from=2&to=2")).Diff.ShouldBeEmpty();
        (await DiffAsync("from=1&to=2")).Diff.ShouldContain("-two\n+2\n");
    }

    [Theory]
    [InlineData(600, false)]
    [InlineData(601, true)]
    public async Task A_text_its_writer_replaces_within_ten_minutes_is_not_kept(int seconds, bool kept)
    {
        _clock.Stop();
        await SaveAsync(new(Description: "draft"));
        _clock.Advance(TimeSpan.FromSeconds(seconds));
        await SaveAsync(new(Description: "final"));

        var asked = await VersionAsync(2);
        (asked.Version, asked.Description).ShouldBe(kept ? (2, "draft") : (3, "final"));
    }

    [Fact]
    public async Task Another_person_or_surface_always_keeps_the_text()
    {
        using var agent = await AgentAsync("claude");
        await SaveAsync(new(Description: "by the agent"), agent);
        await SaveAsync(new(Description: "by me"));
        using var fromCli = new HttpRequestMessage(HttpMethod.Patch, $"{Issues}/{Key}") { Content = JsonContent.Create(new UpdateIssueRequest(Description: "by me, elsewhere"), options: Json.Options) };
        fromCli.Headers.Add("X-Kupro-Client", "cli");
        (await _client.SendAsync(fromCli, Ct)).EnsureSuccessStatusCode();

        (await VersionAsync(1)).Description.ShouldBe("one\ntwo\nthree");
        (await VersionAsync(2)).Description.ShouldBe("by the agent");
        (await VersionAsync(3)).Description.ShouldBe("by me");
    }

    [Fact]
    public async Task A_writer_whose_version_was_not_kept_gets_the_whole_current_text()
    {
        await SaveAsync(new(Description: "draft"));
        await SaveAsync(new(Description: "final"));

        var refused = await _client.PatchAsJsonAsync($"{Issues}/{Key}", new UpdateIssueRequest(Description: "mine", IfVersion: 2), Json.Options, Ct);

        await ShouldBeProblemAsync(refused, HttpStatusCode.Conflict, "description_changed");
        using var problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
        problem.RootElement.GetProperty("descriptionChange").Deserialize<DescriptionChange>(Json.Options).ShouldBe(new DescriptionChange(3, 2, "", "final"));

        // Version 3 is kept from here on, but a diff from it would leave out what changed between 2 and 3.
        using var agent = await AgentAsync("claude");
        await SaveAsync(new(Description: "by the agent"), agent);
        var again = await _client.PatchAsJsonAsync($"{Issues}/{Key}", new UpdateIssueRequest(Description: "mine", IfVersion: 2), Json.Options, Ct);
        using var later = JsonDocument.Parse(await again.Content.ReadAsStringAsync(Ct));
        later.RootElement.GetProperty("descriptionChange").Deserialize<DescriptionChange>(Json.Options).ShouldBe(new DescriptionChange(4, 2, "", "by the agent"));
    }

    [Fact]
    public async Task Edits_change_only_their_passage_whatever_the_line_endings()
    {
        await SaveAsync(new(Description: "# Spec\r\n\r\nFirst line\r\nSecond line\r\n"));

        var saved = await SaveAsync(new(DescriptionEdits: [new("First line\nSecond", "1st line\n2nd"), new("# Spec", "# The spec")]));

        (saved.Description, saved.Version).ShouldBe(("# The spec\n\n1st line\n2nd line\n", 3));
        (await SaveAsync(new(DescriptionEdits: [new("\n1st line", "")]))).Description.ShouldBe("# The spec\n\n2nd line\n");
    }

    [Theory]
    [InlineData("four", "description_edit_not_found")]
    [InlineData("o", "description_edit_ambiguous")]
    public async Task An_edit_that_matches_zero_or_two_places_changes_nothing(string old, string code)
    {
        await ShouldBeProblemAsync(await _client.PatchAsJsonAsync($"{Issues}/{Key}",
            new UpdateIssueRequest(DescriptionEdits: [new("three", "3"), new(old, "x")]), Json.Options, Ct), HttpStatusCode.BadRequest, code);

        (await IssueAsync()).Description.ShouldBe("one\ntwo\nthree");
    }

    [Fact]
    public async Task Edits_do_not_mix_with_a_whole_description_or_grow_past_the_limit()
    {
        DescriptionEdit[] edits = [new("two", "2")];
        await ShouldBeProblemAsync(await _client.PatchAsJsonAsync($"{Issues}/{Key}", new UpdateIssueRequest(Description: "x", DescriptionEdits: edits), Json.Options, Ct),
            HttpStatusCode.BadRequest, "invalid_description_change");
        await ShouldBeProblemAsync(await _client.PatchAsJsonAsync($"{Issues}/{Key}", new UpdateIssueRequest(Clear: [IssueField.Description], DescriptionEdits: edits), Json.Options, Ct),
            HttpStatusCode.BadRequest, "invalid_description_change");
        await ShouldBeProblemAsync(await _client.PatchAsJsonAsync($"{Issues}/{Key}",
            new UpdateIssueRequest(DescriptionEdits: [new("two", new string('x', DescriptionRules.MaxLength))]), Json.Options, Ct),
            HttpStatusCode.BadRequest, "description_too_long");
    }

    [Fact]
    public async Task Guests_read_versions_and_other_workspaces_do_not()
    {
        var guestUser = TestUser.New();
        using var guest = Factory.CreateUserClient(guestUser);
        var invite = await ReadAsync<MemberResponse>(await _client.PostAsJsonAsync($"/api/v1/workspaces/{_workspace.Slug}/members",
            new InviteMemberRequest(guestUser.Email, WorkspaceRole.Guest), Json.Options, Ct), HttpStatusCode.Created);
        await guest.PostAsync($"/api/v1/invites/{invite.Id}/accept", null, Ct);
        (await GetAsync<IssueVersionResponse>(guest, $"{Issues}/{Key}/versions/1")).Description.ShouldBe("one\ntwo\nthree");

        var (stranger, theirs, _) = await NewWorkspaceAsync("Other");
        (await stranger.GetAsync($"{Issues}/{Key}/versions/1", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await ShouldBeProblemAsync(await stranger.GetAsync($"/api/v1/workspaces/{theirs.Slug}/issues/{Key}/versions/1", Ct), HttpStatusCode.NotFound, "issue_not_found");
        await ShouldBeProblemAsync(await stranger.GetAsync($"/api/v1/workspaces/{theirs.Slug}/issues/{Key}/diff?from=1", Ct), HttpStatusCode.NotFound, "issue_not_found");
    }

    [Fact]
    public async Task A_text_from_before_versions_reads_without_a_writer_and_goes_with_its_issue()
    {
        await WithDbAsync(db => db.Issues.ExecuteUpdateAsync(s => s
            .SetProperty(i => i.DescriptionById, (Guid?)null).SetProperty(i => i.DescriptionVia, (Surface?)null).SetProperty(i => i.DescriptionAt, (DateTimeOffset?)null), Ct));
        await SaveAsync(new(Description: "new"));

        var old = await VersionAsync(1);
        (old.Description, old.By, old.Via, old.At).ShouldBe(("one\ntwo\nthree", null, null, null));

        (await _client.DeleteAsync($"{Issues}/{Key}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await WithDbAsync(async db => (await db.IssueVersions.CountAsync(Ct)).ShouldBe(0));
    }

    private async Task<IssueDetail> SaveAsync(UpdateIssueRequest change, HttpClient? client = null) =>
        await ReadAsync<IssueDetail>(await (client ?? _client).PatchAsJsonAsync($"{Issues}/{Key}", change, Json.Options, Ct));

    private Task<IssueDetail> IssueAsync() => GetAsync<IssueDetail>(_client, $"{Issues}/{Key}");

    private Task<IssueVersionResponse> VersionAsync(int version) => GetAsync<IssueVersionResponse>(_client, $"{Issues}/{Key}/versions/{version}");

    private Task<IssueDiffResponse> DiffAsync(string query) => GetAsync<IssueDiffResponse>(_client, $"{Issues}/{Key}/diff?{query}");

    private async Task<HttpClient> AgentAsync(string name) =>
        Factory.CreateBearerClient((await NewTokenAsync(_client, new(name, ApiTokenKind.Agent, name, null, _workspace.Slug))).Secret);

    private async Task WithDbAsync(Func<KuproDbContext, Task> work)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<WorkspaceContext>().SetForSystem(_workspace.Id);
        await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>().CreateDbContextAsync(Ct);
        await work(db);
    }

    private sealed class TestClock : TimeProvider
    {
        private TimeSpan _offset;
        private DateTimeOffset? _stopped;

        /// <summary>Time stands still from now on, apart from <see cref="Advance"/>.</summary>
        public void Stop() => _stopped = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        public void Advance(TimeSpan by) => _offset += by;

        public override DateTimeOffset GetUtcNow() => (_stopped ?? DateTimeOffset.UtcNow) + _offset;
    }
}
