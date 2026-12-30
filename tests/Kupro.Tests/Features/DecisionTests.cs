using System.Data.Common;
using System.Net;
using Kupro.Api.Data;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Decisions;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Tokens;
using Kupro.Api.Features.Workspaces;
using Kupro.Tests.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Kupro.Tests.Features;

/// <summary>Decisions on an issue (task 091 part 2).</summary>
public sealed class DecisionTests(PostgresFixture postgres) : ApiTestBase(postgres)
{
    private const string Hash = "0123456789abcdef0123456789abcdef01234567";

    private HttpClient _client = null!;
    private WorkspaceSummary _workspace = null!;
    private string Ws => $"/api/v1/workspaces/{_workspace.Slug}";

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        (_client, _workspace, _) = await NewWorkspaceAsync();
        await ReadAsync<ProjectResponse>(await _client.PostAsJsonAsync($"{Ws}/projects", new CreateProjectRequest("KUP", "Kupro"), Json.Options, Ct), HttpStatusCode.Created);
        foreach (var title in new[] { "Spec", "Other" })
        {
            await ReadAsync<IssueDetail>(await _client.PostAsJsonAsync($"{Ws}/issues", new CreateIssueRequest("KUP", title), Json.Options, Ct), HttpStatusCode.Created);
        }
    }

    [Fact]
    public async Task An_agent_proposes_and_a_person_decides()
    {
        using var agent = await AgentAsync();

        var proposed = (await ProposeAsync("KUP-1", [Cache() with { RevisitIf = "It gets slow", Code = [new("git@github.com:acme/app.git", Hash, "src/a.cs", "3")] }, Cache("Which queue?")], agent));

        proposed.Select(d => (d.Key, d.Number, d.State)).ShouldBe([("KUP-1", "D1", DecisionState.Open), ("KUP-1", "D2", DecisionState.Open)]);
        proposed[0].CreatedBy.Kind.ShouldBe(MemberKind.Agent);
        proposed[0].Options.Select(o => (o.Letter, o.Title)).ShouldBe([("A", "Postgres"), ("B", "Redis")]);
        proposed[0].Code.ShouldHaveSingleItem().Url.ShouldBe($"https://github.com/acme/app/blob/{Hash}/src/a.cs#L3");

        await ShouldBeProblemAsync(await DecideRawAsync("D1", new("I like it", "A"), agent), HttpStatusCode.Forbidden, "decision_not_human");
        var decided = await DecideAsync("D1", new("Fewer parts to run", "a", IfVersion: 1));

        decided.State.ShouldBe(DecisionState.Decided);
        (decided.Outcome!.Option, decided.Outcome.Text, decided.Outcome.Reason, decided.Outcome.By.Kind).ShouldBe(("A", "Postgres", "Fewer parts to run", MemberKind.Human));
        (await IssueAsync("KUP-1")).Decisions!.Select(d => (d.Number, d.State, d.Outcome, d.Reason))
            .ShouldBe([("D1", DecisionState.Decided, "Postgres", "Fewer parts to run"), ("D2", DecisionState.Open, null, null)]);
        (await IssueAsync("KUP-2")).Decisions.ShouldBeNull();
        (await GetAsync<List<FeedItem>>(_client, $"{Ws}/issues/KUP-1/activity")).Where(f => f.Changes.Any(c => c.Field == "D1"))
            .Select(f => (f.Kind, f.Changes[0].To)).ShouldBe([(FeedItemKind.DecisionProposed, "Where does the cache live?"), (FeedItemKind.DecisionDecided, "Postgres")]);
    }

    [Fact]
    public async Task An_agent_cannot_take_back_or_reword_what_a_person_decided()
    {
        using var agent = await AgentAsync();
        await ProposeAsync("KUP-1", [Cache()], agent);
        await ReadAsync<DecisionResponse>(await UpdateRawAsync("D1", new(WhyItMatters: "Still open, so fine."), agent));
        await DecideAsync("D1", new("Fewer parts", "A"));

        foreach (var change in new UpdateDecisionRequest[] { new(Question: "Where does it not live?"), new(WhyItMatters: "No."), new(Proposal: new("B", "Mine")), new(RevisitIf: "Tomorrow") })
        {
            await ShouldBeProblemAsync(await UpdateRawAsync("D1", change, agent), HttpStatusCode.Forbidden, "decision_not_human");
        }

        await ShouldBeProblemAsync(await agent.DeleteAsync($"{Ws}/issues/KUP-1/decisions/D1/outcome", Ct), HttpStatusCode.Forbidden, "decision_not_human");

        // Where the code is may change without changing what was decided.
        var moved = await ReadAsync<DecisionResponse>(await UpdateRawAsync("D1", new(Code: [new("https://github.com/acme/app", Hash, "b.cs")]), agent));
        (moved.State, moved.Code.Count, moved.Question).ShouldBe((DecisionState.Decided, 1, "Where does the cache live?"));
    }

    [Fact]
    public async Task Guests_read_decisions_and_nothing_else()
    {
        await ProposeAsync("KUP-1", [Cache()]);
        var user = TestUser.New();
        using var guest = Factory.CreateUserClient(user);
        var invited = await ReadAsync<MemberResponse>(await _client.PostAsJsonAsync($"{Ws}/members", new InviteMemberRequest(user.Email, WorkspaceRole.Guest), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<WorkspaceSummary>(await guest.PostAsync($"/api/v1/invites/{invited.Id}/accept", null, Ct));

        (await GetAsync<List<DecisionResponse>>(guest, $"{Ws}/issues/KUP-1/decisions")).Count.ShouldBe(1);
        (await DecideRawAsync("D1", new("Mine", "A"), guest)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await guest.PostAsJsonAsync($"{Ws}/issues/KUP-1/decisions", new ProposeDecisionsRequest([Cache()]), Json.Options, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Reopening_keeps_the_old_outcome_and_so_do_new_options()
    {
        await ProposeAsync("KUP-1", [Cache()]);
        await ShouldBeProblemAsync(await _client.DeleteAsync($"{Ws}/issues/KUP-1/decisions/D1/outcome", Ct), HttpStatusCode.Conflict, "decision_not_decided");
        await DecideAsync("D1", new("Fewer parts", "A"));
        await ShouldBeProblemAsync(await DecideRawAsync("D1", new("Changed my mind", "B")), HttpStatusCode.Conflict, "decision_decided");

        var reopened = await ReadAsync<DecisionResponse>(await _client.DeleteAsync($"{Ws}/issues/KUP-1/decisions/D1/outcome", Ct));
        (reopened.State, reopened.Outcome, reopened.Version).ShouldBe((DecisionState.Open, null, 1));
        reopened.Earlier.ShouldHaveSingleItem().Outcome.Text.ShouldBe("Postgres");

        await DecideAsync("D1", new("Speed after all", "B"));
        var reworded = await ReadAsync<DecisionResponse>(await UpdateRawAsync("D1", new(WhyItMatters: "Moving it takes a week.")));
        reworded.State.ShouldBe(DecisionState.Decided, "the options on the table are the same");
        var changed = await ReadAsync<DecisionResponse>(await UpdateRawAsync("D1", new(Options: [Option("In memory"), Option("Redis")], Proposal: new("A", "Simplest"))));

        (changed.State, changed.Outcome, changed.Version).ShouldBe((DecisionState.Open, null, 2));
        changed.Earlier.Select(e => (e.Outcome.Option, e.Outcome.Text)).ShouldBe([("A", "Postgres"), ("B", "Redis")]);
        await ShouldBeProblemAsync(await DecideRawAsync("D1", new("Fewer parts", "A", IfVersion: 1)), HttpStatusCode.Conflict, "decision_changed");
        (await DecideAsync("D1", new("Simplest", "A", IfVersion: 2))).Outcome!.Text.ShouldBe("In memory");
    }

    [Fact]
    public async Task A_decision_is_replaced_once_the_new_one_is_decided()
    {
        await ProposeAsync("KUP-1", [Cache()]);
        await DecideAsync("D1", new("Fewer parts", "A"));

        var next = (await ProposeAsync("KUP-2", [Cache("Do we still want Postgres?") with { Replaces = "kup-1 d1" }])).Single();
        next.Replaces.ShouldBe("KUP-1 D1");
        (await DecisionAsync("KUP-1")).State.ShouldBe(DecisionState.Decided, "a proposal overturns nothing");

        await DecideAsync("D1", new("It got slow", "B"), "KUP-2");
        var old = await DecisionAsync("KUP-1");
        (old.State, old.ReplacedBy, old.Outcome!.Text).ShouldBe((DecisionState.Replaced, "KUP-2 D1", "Postgres"));
        (await IssueAsync("KUP-1")).Decisions!.Single().ReplacedBy.ShouldBe("KUP-2 D1");
        await ShouldBeProblemAsync(await _client.DeleteAsync($"{Ws}/issues/KUP-1/decisions/D1/outcome", Ct), HttpStatusCode.Conflict, "decision_replaced");
        await ShouldBeProblemAsync(await ProposeRawAsync("KUP-1", [Cache() with { Replaces = "D1" }]), HttpStatusCode.Conflict, "decision_replaced");

        // Taking the new one back puts the old one in force again.
        await ReadAsync<DecisionResponse>(await _client.DeleteAsync($"{Ws}/issues/KUP-2/decisions/D1/outcome", Ct));
        (await DecisionAsync("KUP-1")).State.ShouldBe(DecisionState.Decided);
    }

    [Fact]
    public async Task Deleting_an_issue_takes_its_decisions_and_leaves_those_that_replaced_them()
    {
        await ProposeAsync("KUP-1", [Cache()]);
        await ProposeAsync("KUP-2", [Cache("Again?") with { Replaces = "KUP-1 D1" }]);
        await DecideAsync("D1", new("Yes", "A"), "KUP-2");

        (await _client.DeleteAsync($"{Ws}/issues/KUP-1", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var left = await DecisionAsync("KUP-2");
        (left.State, left.Replaces).ShouldBe((DecisionState.Decided, null));
    }

    [Fact]
    public async Task Search_finds_open_decisions_and_what_was_rejected()
    {
        await ProposeAsync("KUP-1", [Cache(), Cache("Which queue?")]);
        await ProposeAsync("KUP-2", [Cache("Which colour?") with { Options = [Option("Blue"), Option("Green")] }]);
        await DecideAsync("D1", new("Fewer parts", "A"));

        (await SearchAsync("decision:open")).ShouldBe(["KUP-1", "KUP-2"]);
        await DecideAsync("D2", new("Because", Text: "Neither"));
        (await SearchAsync("decision:open")).ShouldBe(["KUP-2"]);
        (await SearchAsync("decision:decided")).ShouldBe(["KUP-1"]);
        (await SearchAsync("decision:open,decided")).ShouldBe(["KUP-1", "KUP-2"]);
        (await SearchAsync("decision:replaced")).ShouldBeEmpty();
        (await SearchAsync("redis")).ShouldBe(["KUP-1"], "the rejected option");
        (await SearchAsync("neither")).ShouldBe(["KUP-1"], "an outcome in words");
        await ShouldBeProblemAsync(await _client.GetAsync($"{Ws}/issues?q=decision:maybe", Ct), HttpStatusCode.BadRequest, "invalid_query");

        await ReadAsync<DecisionResponse>(await _client.DeleteAsync($"{Ws}/issues/KUP-1/decisions/D1/outcome", Ct));
        (await SearchAsync("decision:open")).ShouldBe(["KUP-1", "KUP-2"]);
    }

    [Theory]
    [InlineData("updated")]
    [InlineData("created")]
    [InlineData("priority")]
    [InlineData("rank")]
    [InlineData("relevance")]
    public async Task Search_pages_through_every_issue_whose_decision_has_the_text(string sort)
    {
        await ReadAsync<IssueDetail>(await _client.PostAsJsonAsync($"{Ws}/issues", new CreateIssueRequest("KUP", "Third"), Json.Options, Ct), HttpStatusCode.Created);
        foreach (var key in new[] { "KUP-2", "KUP-1", "KUP-3" })
        {
            await ProposeAsync(key, [Cache(), Cache("Which queue?")]);
        }

        var found = new List<string>();
        string? cursor = null;
        do
        {
            var page = await GetAsync<IssuePage>(_client, $"{Ws}/issues?q=redis&sort={sort}&limit=1{(cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}")}");
            found.AddRange(page.Items.Select(i => i.Key));
            cursor = page.NextCursor;
        }
        while (cursor is not null && found.Count < 5);

        found.Order(StringComparer.Ordinal).ShouldBe(["KUP-1", "KUP-2", "KUP-3"]);
    }

    [Fact]
    public async Task A_write_whose_answer_got_lost_happens_once()
    {
        await using var app = Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.ConfigureDbContext<KuproDbContext>(o => o.AddInterceptors(new LoseTheAnswer()))));
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", (await NewTokenAsync(_client, new("mine", ApiTokenKind.Personal, null, null, _workspace.Slug))).Secret);

        await ProposeAsync("KUP-1", [Cache()], client);
        (await DecisionAsync("KUP-1")).Number.ShouldBe("D1");
        (await ReadAsync<DecisionResponse>(await DecideRawAsync("D1", new("Fewer parts", "A"), client))).State.ShouldBe(DecisionState.Decided);
        (await ReadAsync<DecisionResponse>(await client.DeleteAsync($"{Ws}/issues/KUP-1/decisions/D1/outcome", Ct))).Earlier.Count.ShouldBe(1);
    }

    /// <summary>Commits every change to a decision, and then fails as if the answer never came.</summary>
    private sealed class LoseTheAnswer : DbTransactionInterceptor
    {
        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) =>
            eventData.Context!.ChangeTracker.Entries<Decision>().Any() ? throw new TimeoutException("The connection was lost.") : Task.CompletedTask;
    }

    [Fact]
    public async Task A_batch_is_all_or_nothing_and_says_which_one_is_wrong()
    {
        var refused = await ProposeRawAsync("KUP-1", [Cache(), Cache() with { Proposal = new("F", "Best") }]);
        await ShouldBeProblemAsync(refused, HttpStatusCode.BadRequest, "invalid_decision");
        (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("items[1]: ");
        (await GetAsync<List<DecisionResponse>>(_client, $"{Ws}/issues/KUP-1/decisions")).ShouldBeEmpty();

        await ShouldBeProblemAsync(await ProposeRawAsync("KUP-9", [Cache()]), HttpStatusCode.NotFound, "issue_not_found");
        await ShouldBeProblemAsync(await ProposeRawAsync("KUP-1", [Cache() with { Replaces = "D7" }]), HttpStatusCode.NotFound, "decision_not_found");
        await ShouldBeProblemAsync(await DecideRawAsync("D7", new("Why", "A")), HttpStatusCode.NotFound, "decision_not_found");
        await ShouldBeProblemAsync(await DecideRawAsync("nonsense", new("Why", "A")), HttpStatusCode.NotFound, "decision_not_found");
    }

    [Fact]
    public async Task Numbers_stay_unique_when_several_propose_at_once()
    {
        await Task.WhenAll(Enumerable.Range(0, 6).Select(n => ProposeAsync("KUP-1", [Cache($"Question {n}?")])));

        (await GetAsync<List<DecisionResponse>>(_client, $"{Ws}/issues/KUP-1/decisions")).Select(d => d.Number).ShouldBe(["D1", "D2", "D3", "D4", "D5", "D6"]);
    }

    [Fact]
    public async Task Another_workspace_sees_and_reaches_none_of_it()
    {
        await ProposeAsync("KUP-1", [Cache()]);
        var (stranger, theirs, _) = await NewWorkspaceAsync("Theirs");
        var ws = $"/api/v1/workspaces/{theirs.Slug}";
        await ReadAsync<ProjectResponse>(await stranger.PostAsJsonAsync($"{ws}/projects", new CreateProjectRequest("OTH", "Other"), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<IssueDetail>(await stranger.PostAsJsonAsync($"{ws}/issues", new CreateIssueRequest("OTH", "Mine"), Json.Options, Ct), HttpStatusCode.Created);

        await ShouldBeProblemAsync(await stranger.GetAsync($"{ws}/issues/KUP-1/decisions", Ct), HttpStatusCode.NotFound, "issue_not_found");
        await ShouldBeProblemAsync(await stranger.PostAsJsonAsync($"{ws}/issues/OTH-1/decisions", new ProposeDecisionsRequest([Cache() with { Replaces = "KUP-1 D1" }]), Json.Options, Ct),
            HttpStatusCode.NotFound, "issue_not_found");
        (await GetAsync<IssuePage>(stranger, $"{ws}/issues?q=redis")).Items.ShouldBeEmpty();
        (await GetAsync<IssuePage>(stranger, $"{ws}/issues?q=decision:open")).Items.ShouldBeEmpty();
    }

    private static DecisionOption Option(string title) => new(title, "Something", "Something else");

    private static ProposeDecisionRequest Cache(string question = "Where does the cache live?") =>
        new(question, "It is hard to move.", [Option("Postgres"), Option("Redis")], new("A", "Fewer parts"));

    private Task<HttpResponseMessage> ProposeRawAsync(string key, ProposeDecisionRequest[] items, HttpClient? client = null) =>
        (client ?? _client).PostAsJsonAsync($"{Ws}/issues/{key}/decisions", new ProposeDecisionsRequest(items), Json.Options, Ct);

    private async Task<List<DecisionResponse>> ProposeAsync(string key, ProposeDecisionRequest[] items, HttpClient? client = null) =>
        await ReadAsync<List<DecisionResponse>>(await ProposeRawAsync(key, items, client), HttpStatusCode.Created);

    private Task<HttpResponseMessage> DecideRawAsync(string number, DecideRequest request, HttpClient? client = null, string key = "KUP-1") =>
        (client ?? _client).PutAsJsonAsync($"{Ws}/issues/{key}/decisions/{number}/outcome", request, Json.Options, Ct);

    private async Task<DecisionResponse> DecideAsync(string number, DecideRequest request, string key = "KUP-1") =>
        await ReadAsync<DecisionResponse>(await DecideRawAsync(number, request, key: key));

    private Task<HttpResponseMessage> UpdateRawAsync(string number, UpdateDecisionRequest request, HttpClient? client = null) =>
        (client ?? _client).PatchAsJsonAsync($"{Ws}/issues/KUP-1/decisions/{number}", request, Json.Options, Ct);

    private async Task<DecisionResponse> DecisionAsync(string key) => (await GetAsync<List<DecisionResponse>>(_client, $"{Ws}/issues/{key}/decisions")).Single();

    private Task<IssueDetail> IssueAsync(string key) => GetAsync<IssueDetail>(_client, $"{Ws}/issues/{key}");

    private async Task<List<string>> SearchAsync(string q) =>
        [.. (await GetAsync<IssuePage>(_client, $"{Ws}/issues?q={Uri.EscapeDataString(q)}")).Items.Select(i => i.Key).Order(StringComparer.Ordinal)];

    private async Task<HttpClient> AgentAsync() =>
        Factory.CreateBearerClient((await NewTokenAsync(_client, new("claude", ApiTokenKind.Agent, "claude", null, _workspace.Slug))).Secret);
}
