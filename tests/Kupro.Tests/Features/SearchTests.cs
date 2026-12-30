using System.Net;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Plan;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Sprints;
using Kupro.Api.Features.Workspaces;
using Kupro.Tests.Infrastructure;

namespace Kupro.Tests.Features;

/// <summary>Task 009: full-text and typo-tolerant search with the shared <c>key:value</c> filter syntax.</summary>
public sealed class SearchTests(PostgresFixture postgres) : ApiTestBase(postgres)
{
    private HttpClient _client = null!;
    private WorkspaceSummary _workspace = null!;
    private string Ws => $"/api/v1/workspaces/{_workspace.Slug}";

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        (_client, _workspace, _) = await NewWorkspaceAsync();
        await ReadAsync<ProjectResponse>(await _client.PostAsJsonAsync($"{Ws}/projects", new CreateProjectRequest("KUP", "Kupro"), Json.Options, Ct),
            HttpStatusCode.Created);
        await ReadAsync<ProjectResponse>(await _client.PostAsJsonAsync($"{Ws}/projects", new CreateProjectRequest("WEB", "Website"), Json.Options, Ct),
            HttpStatusCode.Created);
        var response = await _client.PostAsJsonAsync($"{Ws}/issues/bulk", new CreateIssuesRequest(
        [
            new("KUP", "Render dependency curves", IssueType.Feature, State: IssueState.Todo, Assignee: "me"),                   // KUP-1
            new("KUP", "Plan epics", IssueType.Epic, Description: "Rendering the delivery plan for every project."),             // KUP-2
            new("KUP", "Kortene flyttes", Description: "Når man trækker kortene, skal de flyttes til den rigtige måned."),     // KUP-3
            new("KUP", "Billing export", State: IssueState.Done, Labels: ["bug"]),                                               // KUP-4
            new("WEB", "Render the landing page", State: IssueState.Todo),                                                       // WEB-1
        ]), Json.Options, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Free_text_matches_stemmed_words_in_title_and_description_best_first()
    {
        var page = await SearchAsync("rendering");

        // Title matches (weight A) outrank the description match (weight B).
        Keys(page).ShouldBe(["KUP-1", "WEB-1", "KUP-2"], ignoreOrder: true);
        Keys(page)[^1].ShouldBe("KUP-2");
    }

    [Fact]
    public async Task Title_match_is_typo_tolerant()
    {
        Keys(await SearchAsync("dependancy")).ShouldBe(["KUP-1"]);
        Keys(await SearchAsync("biling exprt")).ShouldBe(["KUP-4"]);
    }

    [Fact]
    public async Task Danish_text_is_stemmed_as_Danish()
    {
        Keys(await SearchAsync("kort måneder")).ShouldBe(["KUP-3"]);
    }

    [Fact]
    public async Task Issue_key_finds_the_issue()
    {
        Keys(await SearchAsync("kup-4")).ShouldContain("KUP-4");
        Keys(await SearchAsync("kup-4"))[0].ShouldBe("KUP-4");
    }

    [Theory]
    [InlineData("RENDER-7")]
    [InlineData(" render-7 ")]
    public async Task An_old_key_finds_its_issue_and_ranks_it_first(string q)
    {
        // Without its old key KUP-4 isn't a match at all; WEB-2 matches on both words.
        await AddAliasesAsync(_workspace.Id, ("RENDER-7", "KUP-4"));
        (await _client.PostAsJsonAsync($"{Ws}/issues", new CreateIssueRequest("WEB", "Render 7 pages"), Json.Options, Ct)).EnsureSuccessStatusCode();

        Keys(await SearchAsync(q))[..2].ShouldBe(["KUP-4", "WEB-2"]);
        var updated = Keys(await SearchAsync(q, "&sort=updated"));
        updated[0].ShouldBe("WEB-2");
        updated.ShouldContain("KUP-4");
        Keys(await SearchAsync($"{q} project:WEB")).ShouldNotContain("KUP-4");
    }

    [Fact]
    public async Task An_old_key_never_finds_an_issue_in_another_workspace()
    {
        await AddAliasesAsync(_workspace.Id, ("OLD-9", "KUP-4"));
        var (other, otherWorkspace, _) = await NewWorkspaceAsync("Other");

        (await GetAsync<IssuePage>(other, $"/api/v1/workspaces/{otherWorkspace.Slug}/issues?q=OLD-9")).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task Filters_in_the_query_combine_with_text_and_parameters()
    {
        Keys(await SearchAsync("render state:todo assignee:me")).ShouldBe(["KUP-1"]);
        Keys(await SearchAsync("render project:web")).ShouldBe(["WEB-1"]);
        Keys(await SearchAsync("type:epic,feature")).ShouldBe(["KUP-2", "KUP-1"], ignoreOrder: true);
        Keys(await SearchAsync("label:BUG")).ShouldBe(["KUP-4"]);
        Keys(await SearchAsync("state:in-progress")).ShouldBeEmpty();
        Keys(await SearchAsync("render project:kup", "&state=todo")).ShouldBe(["KUP-1"]);
    }

    [Fact]
    public async Task Sprint_current_means_the_active_sprint()
    {
        var sprint = await ReadAsync<SprintResponse>(await _client.PostAsJsonAsync($"{Ws}/sprints",
            new CreateSprintRequest("KUP", "Sprint 1", new DateOnly(2026, 10, 5), new DateOnly(2026, 10, 16)), Json.Options, Ct),
            HttpStatusCode.Created);
        await ReadAsync<SprintResponse>(await _client.PostAsync($"{Ws}/sprints/{sprint.Id}/start", null, Ct));
        (await _client.PatchAsJsonAsync($"{Ws}/issues/KUP-3", new UpdateIssueRequest(Sprint: sprint.Id.ToString()), Json.Options, Ct))
            .EnsureSuccessStatusCode();

        Keys(await SearchAsync("sprint:current")).ShouldBe(["KUP-3"]);
        Keys(await SearchAsync("kort sprint:none")).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("state:nope")]
    [InlineData("type:story")]
    [InlineData("assignee:me assignee:none")]
    [InlineData("label:")]
    [InlineData("label:\"\"")]
    [InlineData("due:soon")]
    [InlineData("due:<=31-01-2027")]
    [InlineData("due:<=")]
    [InlineData("due:<=none")]
    [InlineData("due:<=milestone:")]
    [InlineData("due:<2027-01-01 due:>2026-01-01")]
    public async Task Invalid_filters_are_rejected(string q)
    {
        await ShouldBeProblemAsync(await _client.GetAsync($"{Ws}/issues?q={Uri.EscapeDataString(q)}", Ct),
            HttpStatusCode.BadRequest, "invalid_query");
    }

    [Theory]
    [InlineData("due:<=2027-01-31", "KUP-1 KUP-2 WEB-1")]
    [InlineData("due:<2027-01-31", "KUP-1")]
    [InlineData("due:>=2027-01-31", "KUP-2 KUP-3 WEB-1")]
    [InlineData("due:>2027-01-31", "KUP-3")]
    [InlineData("due:2027-01-31", "KUP-2 WEB-1")]
    [InlineData("due:none", "KUP-4")]
    [InlineData("render DUE:<=2027-01-31 project:web", "WEB-1")]
    public async Task Due_filters_by_date(string q, string keys)
    {
        await SetDueDatesAsync();

        Keys(await SearchAsync(q)).ShouldBe(keys.Split(' '), ignoreOrder: true);
    }

    [Fact]
    public async Task A_quoted_filter_word_is_text()
    {
        await _client.PostAsJsonAsync($"{Ws}/issues", new CreateIssueRequest("KUP", "Invoice due: Friday"), Json.Options, Ct);

        (await SearchAsync("\"invoice due: Friday\"")).Items.ShouldHaveSingleItem().Title.ShouldBe("Invoice due: Friday");
        await ShouldFailAsync("invoice due: Friday", "invalid_query", "put it in quotes");
    }

    [Fact]
    public async Task Due_takes_a_workspace_milestone_by_name()
    {
        await SetDueDatesAsync();
        await AddMilestoneAsync("Spring workshop", Workshop);

        Keys(await SearchAsync("due:<=milestone:\"spring WORKSHOP\"")).ShouldBe(["KUP-1", "KUP-2", "WEB-1"], ignoreOrder: true);
        Keys(await SearchAsync("due:>milestone:\"Spring workshop\"")).ShouldBe(["KUP-3"]);
        Keys(await SearchAsync("due:<milestone:\"Spring workshop\" project:kup")).ShouldBe(["KUP-1"]);
    }

    [Fact]
    public async Task A_doubled_quote_is_a_literal_one_in_a_quoted_value()
    {
        await SetDueDatesAsync();
        await AddMilestoneAsync("Workshop \"A\"", Workshop);
        await AddMilestoneAsync("Workshop A", Workshop.AddDays(-1));

        Keys(await SearchAsync("due:<=milestone:\"Workshop \"\"A\"\"\" project:KUP")).ShouldBe(["KUP-1", "KUP-2"], ignoreOrder: true);
        Keys(await SearchAsync("due:<=milestone:\"Workshop A\"")).ShouldBe(["KUP-1"]);
    }

    [Fact]
    public async Task A_projects_milestone_covers_only_that_projects_issues()
    {
        await SetDueDatesAsync();
        await AddMilestoneAsync("Workshop", Workshop, "WEB");

        Keys(await SearchAsync("due:<=milestone:Workshop")).ShouldBe(["WEB-1"]);
        await ShouldFailAsync("due:<=milestone:Workshop project:KUP", "invalid_filter", "Workshop");
        await ShouldFailAsync("due:<=milestone:Workshop", "invalid_filter", "Workshop", "&project=KUP");
    }

    [Fact]
    public async Task An_unknown_milestone_is_an_error_not_an_empty_list()
    {
        await AddMilestoneAsync("100% done", Workshop);

        await ShouldFailAsync("due:<=milestone:Launch", "invalid_filter", "Launch");
        await ShouldFailAsync("due:<=milestone:\"%\"", "invalid_filter", "%");
    }

    [Fact]
    public async Task A_milestone_name_with_two_dates_is_ambiguous_and_lists_them()
    {
        await SetDueDatesAsync();
        await AddMilestoneAsync("Workshop", Workshop);
        await AddMilestoneAsync("Workshop", new DateOnly(2027, 4, 1), "KUP");
        await AddMilestoneAsync("Demo", Workshop, "WEB");
        await AddMilestoneAsync("Demo", new DateOnly(2027, 5, 1), "WEB");

        // The workspace's and a project's.
        await ShouldFailAsync("due:<=milestone:Workshop", "ambiguous_milestone", "2027-01-31 (workspace), 2027-04-01 (KUP)");
        await ShouldFailAsync("due:<=milestone:Workshop project:KUP", "ambiguous_milestone", "2027-01-31 (workspace), 2027-04-01 (KUP)");
        // Two in one project.
        await ShouldFailAsync("due:<=milestone:Demo project:WEB", "ambiguous_milestone", "2027-01-31 (WEB), 2027-05-01 (WEB)");
        // The other project's milestone isn't meant, so only the workspace's is left.
        Keys(await SearchAsync("due:<=milestone:Workshop project:WEB")).ShouldBe(["WEB-1"]);
    }

    [Fact]
    public async Task Milestones_with_the_same_name_and_date_are_not_ambiguous()
    {
        await SetDueDatesAsync();
        await AddMilestoneAsync("Workshop", Workshop, "KUP");
        await AddMilestoneAsync("Workshop", Workshop, "WEB");

        Keys(await SearchAsync("due:<=milestone:Workshop")).ShouldBe(["KUP-1", "KUP-2", "WEB-1"], ignoreOrder: true);
    }

    [Fact]
    public async Task Another_workspaces_milestone_is_unknown()
    {
        var (other, otherWorkspace, _) = await NewWorkspaceAsync();
        (await other.PostAsJsonAsync($"/api/v1/workspaces/{otherWorkspace.Slug}/milestones", new CreateMilestoneRequest("Secret", Workshop), Json.Options, Ct))
            .EnsureSuccessStatusCode();

        await ShouldFailAsync("due:<=milestone:Secret", "invalid_filter", "Secret");
    }

    [Fact]
    public async Task Relevance_pages_cover_every_match_once()
    {
        var first = await SearchAsync("render", "&limit=2");
        first.Items.Count.ShouldBe(2);
        first.NextCursor.ShouldNotBeNull();

        var second = await SearchAsync("render", $"&limit=2&cursor={first.NextCursor}");
        var all = Keys(first).Concat(Keys(second)).ToList();
        all.ShouldBeUnique();
        all.ShouldBe(Keys(await SearchAsync("render", "&limit=50")));
    }

    [Fact]
    public async Task Relevance_ranks_the_newest_matches_and_sort_by_updated_reaches_the_rest()
    {
        for (var batch = 0; batch < 10; batch++)
        {
            var items = Enumerable.Range(0, 100).Select(i => new CreateIssueRequest("WEB", $"Render filler {batch}-{i}")).ToList();
            (await _client.PostAsJsonAsync($"{Ws}/issues/bulk", new CreateIssuesRequest(items), Json.Options, Ct)).EnsureSuccessStatusCode();
        }

        var ranked = await AllKeysAsync("&limit=200");
        ranked.Count.ShouldBe(1000);
        ranked.ShouldNotContain("KUP-1", "older than the 1,000 newest matches");

        var updated = await AllKeysAsync("&limit=200&sort=updated");
        updated.Count.ShouldBe(1003);
        updated.ShouldContain("KUP-1");
    }

    [Fact]
    public async Task Search_never_crosses_workspaces()
    {
        var (other, otherWorkspace, _) = await NewWorkspaceAsync("Other");
        var page = await GetAsync<IssuePage>(other, $"/api/v1/workspaces/{otherWorkspace.Slug}/issues?q=render");
        page.Items.ShouldBeEmpty();
    }

    private Task<IssuePage> SearchAsync(string q, string extra = "") =>
        GetAsync<IssuePage>(_client, $"{Ws}/issues?q={Uri.EscapeDataString(q)}{extra}");

    private async Task<List<string>> AllKeysAsync(string extra)
    {
        var keys = new List<string>();
        string? cursor = null;
        do
        {
            var page = await SearchAsync("render", cursor is null ? extra : $"{extra}&cursor={Uri.EscapeDataString(cursor)}");
            keys.AddRange(Keys(page));
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        return keys;
    }

    private static readonly DateOnly Workshop = new(2027, 1, 31);

    /// <summary>KUP-1 before the workshop, KUP-2 and WEB-1 on the day, KUP-3 the day after, KUP-4 undated.</summary>
    private async Task SetDueDatesAsync()
    {
        foreach (var (key, due) in new[] { ("KUP-1", Workshop.AddDays(-1)), ("KUP-2", Workshop), ("WEB-1", Workshop), ("KUP-3", Workshop.AddDays(1)) })
        {
            (await _client.PatchAsJsonAsync($"{Ws}/issues/{key}", new UpdateIssueRequest(DueDate: due), Json.Options, Ct)).EnsureSuccessStatusCode();
        }
    }

    private async Task AddMilestoneAsync(string name, DateOnly date, string? project = null) =>
        (await _client.PostAsJsonAsync($"{Ws}/milestones", new CreateMilestoneRequest(name, date, project), Json.Options, Ct)).EnsureSuccessStatusCode();

    private async Task ShouldFailAsync(string q, string code, string detail, string more = "")
    {
        var response = await _client.GetAsync($"{Ws}/issues?q={Uri.EscapeDataString(q)}{more}", Ct);
        (await response.Content.ReadAsStringAsync(Ct)).ShouldContain(detail);
        await ShouldBeProblemAsync(response, HttpStatusCode.BadRequest, code);
    }

    private static List<string> Keys(IssuePage page) => page.Items.Select(i => i.Key).ToList();
}
