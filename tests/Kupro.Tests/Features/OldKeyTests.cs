using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Kupro.Api.Data;
using Kupro.Api.Features.Attachments;
using Kupro.Api.Features.Comments;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Voice;
using Kupro.Api.Features.Workspaces;
using Kupro.Tests.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Kupro.Tests.Features;

/// <summary>Task 086: every operation that takes an issue key also takes the key the issue had before an import.</summary>
[Collection(nameof(StorageTests))]
public sealed class OldKeyTests(PostgresFixture postgres, StorageFixture storage)
    : ApiTestBase(postgres, storage.Settings), IClassFixture<StorageFixture>
{
    private HttpClient _client = null!;
    private WorkspaceSummary _workspace = null!;
    private TestUser _user = null!;
    private string Ws => $"/api/v1/workspaces/{_workspace.Slug}";
    private string Issues => $"{Ws}/issues";

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        (_client, _workspace, _user) = await NewWorkspaceAsync();
        await ReadAsync<ProjectResponse>(await _client.PostAsJsonAsync($"{Ws}/projects", new CreateProjectRequest("KUP", "Kupro"), Json.Options, Ct),
            HttpStatusCode.Created);
        (await _client.PatchAsJsonAsync(Ws, new UpdateWorkspaceRequest(TimeRegistration: true), Json.Options, Ct)).EnsureSuccessStatusCode();
    }

    /// <summary>Everything over REST that takes an issue key. <c>other</c> is a second issue, an epic.</summary>
    private Task<HttpResponseMessage> SendAsync(string operation, string key, string other)
    {
        var path = $"{Issues}/{Uri.EscapeDataString(key)}";
        return operation switch
        {
            "get" => _client.GetAsync(path, Ct),
            "activity" => _client.GetAsync($"{path}/activity", Ct),
            "time" => _client.GetAsync($"{path}/time", Ct),
            "log time" => _client.PostAsJsonAsync($"{Ws}/time", new { issue = key, minutes = 30 }, Json.Options, Ct),
            "deletion check" => _client.GetAsync($"{path}/deletion", Ct),
            "delete" => _client.DeleteAsync(path, Ct),
            "update" => _client.PatchAsJsonAsync(path, new UpdateIssueRequest(Title: "Changed"), Json.Options, Ct),
            "bulk update" => _client.PatchAsJsonAsync($"{Issues}/bulk", new { items = new[] { new { key, changes = new { title = "Changed" } } } }, Json.Options, Ct),
            "move" => _client.PostAsJsonAsync($"{path}/move", new MoveIssueRequest(IssueState.Todo), Json.Options, Ct),
            "move after" => _client.PostAsJsonAsync($"{Issues}/{other}/move", new MoveIssueRequest(After: key), Json.Options, Ct),
            "move before" => _client.PostAsJsonAsync($"{Issues}/{other}/move", new MoveIssueRequest(Before: key), Json.Options, Ct),
            "comment" => _client.PostAsJsonAsync($"{path}/comments", new CommentRequest("Hi"), Json.Options, Ct),
            "attach" => _client.PostAsJsonAsync($"{Ws}/attachments", new CreateAttachmentRequest("a.png", "image/png", 10, key), Json.Options, Ct),
            "relate" => _client.PostAsJsonAsync($"{path}/relations", new AddRelationRequest(RelationKind.Blocks, other), Json.Options, Ct),
            "relate to" => _client.PostAsJsonAsync($"{Issues}/{other}/relations", new AddRelationRequest(RelationKind.Blocks, key), Json.Options, Ct),
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
        };
    }

    [Theory]
    [InlineData("get")]
    [InlineData("activity")]
    [InlineData("time")]
    [InlineData("log time")]
    [InlineData("deletion check")]
    [InlineData("delete")]
    [InlineData("update")]
    [InlineData("bulk update")]
    [InlineData("move")]
    [InlineData("move after")]
    [InlineData("move before")]
    [InlineData("comment")]
    [InlineData("attach")]
    [InlineData("relate")]
    [InlineData("relate to")]
    public async Task Takes_the_key_the_old_key_and_any_case_but_never_a_deleted_or_unknown_one(string operation)
    {
        var other = await CreateAsync("Other", IssueType.Epic);
        foreach (var (alias, asked) in new[] { (null, "{0}"), (null, "{0:lower}"), ("PROJ-1", "PROJ-1"), ("PROJ-2", " proj-2 "), ("#4567", "#4567"), (LongUrl, LongUrl) })
        {
            var key = await CreateAsync("Imported");
            if (alias is not null)
            {
                await AddAliasesAsync(_workspace.Id, (alias, key));
            }

            var typed = asked switch { "{0}" => key, "{0:lower}" => key.ToLowerInvariant(), _ => asked };
            var response = await SendAsync(operation, typed, other);
            response.IsSuccessStatusCode.ShouldBeTrue($"{operation} {typed}: {await response.Content.ReadAsStringAsync(Ct)}");
        }

        await ShouldBeProblemAsync(await SendAsync(operation, "KUP-999", other), HttpStatusCode.NotFound, "issue_not_found");

        // The deleted key is also another issue's old key, and still never leads there.
        var gone = await CreateAsync("Gone");
        (await _client.DeleteAsync($"{Issues}/{gone}", Ct)).EnsureSuccessStatusCode();
        await AddAliasesAsync(_workspace.Id, (gone, await CreateAsync("Living")));
        await ShouldNameTheDeletionAsync(await SendAsync(operation, gone, other), HttpStatusCode.NotFound, "issue_not_found", gone);
    }

    [Fact]
    public async Task A_parent_can_be_an_old_key_when_creating_updating_and_listing()
    {
        var epic = await CreateAsync("Epic", IssueType.Epic);
        var gone = await CreateAsync("Gone", IssueType.Epic);
        await AddAliasesAsync(_workspace.Id, ("PROJ-1", epic));
        (await _client.DeleteAsync($"{Issues}/{gone}", Ct)).EnsureSuccessStatusCode();

        var created = await ReadAsync<IssueDetail>(await _client.PostAsJsonAsync(Issues, new CreateIssueRequest("KUP", "Child", Parent: "proj-1"), Json.Options, Ct), HttpStatusCode.Created);
        var updated = await ReadAsync<IssueDetail>(await _client.PatchAsJsonAsync($"{Issues}/{await CreateAsync("Later")}", new UpdateIssueRequest(Parent: "PROJ-1"), Json.Options, Ct));

        (created.Parent!.Key, updated.Parent!.Key).ShouldBe((epic, epic));
        (await GetAsync<IssuePage>(_client, $"{Issues}?parent=proj-1")).Items.Select(i => i.Key).ShouldBe([created.Key, updated.Key], ignoreOrder: true);
        (await GetAsync<IssuePage>(_client, $"{Issues}?parent=PROJ-404")).Items.ShouldBeEmpty();
        await ShouldBeProblemAsync(await _client.PatchAsJsonAsync($"{Issues}/{epic}", new UpdateIssueRequest(Parent: "PROJ-1"), Json.Options, Ct), HttpStatusCode.BadRequest, "invalid_parent");
        await ShouldNameTheDeletionAsync(await _client.PostAsJsonAsync(Issues, new CreateIssueRequest("KUP", "Orphan", Parent: gone), Json.Options, Ct),
            HttpStatusCode.BadRequest, "invalid_parent", gone);
        await ShouldNameTheDeletionAsync(await _client.PatchAsJsonAsync($"{Issues}/{created.Key}", new UpdateIssueRequest(Parent: gone), Json.Options, Ct),
            HttpStatusCode.BadRequest, "invalid_parent", gone);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task A_hash_in_a_batch_is_an_item_of_the_batch_and_never_an_old_key(string padding)
    {
        var epic = await CreateAsync("Imported epic", IssueType.Epic);
        await AddAliasesAsync(_workspace.Id, ("#0", epic), ("#4567", epic));

        var made = await ReadAsync<List<IssueSummary>>(await _client.PostAsJsonAsync($"{Issues}/bulk", new CreateIssuesRequest(
            [new("KUP", "Epic", IssueType.Epic), new("KUP", "Child", Parent: $"{padding}#0{padding}")]), Json.Options, Ct), HttpStatusCode.Created);
        (await GetAsync<IssueDetail>(_client, $"{Issues}/{made[1].Key}")).Parent!.Key.ShouldBe(made[0].Key);

        var refused = await _client.PostAsJsonAsync(Issues, new CreateIssueRequest("KUP", "Child", Parent: $"{padding}#4567{padding}"), Json.Options, Ct);
        (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("use its Kupro key");
        await ShouldBeProblemAsync(refused, HttpStatusCode.BadRequest, "invalid_parent");
    }

    [Fact]
    public async Task An_old_and_a_new_key_in_one_bulk_update_are_the_same_issue()
    {
        var key = await CreateAsync("Imported");
        await AddAliasesAsync(_workspace.Id, ("PROJ-1", key));

        var updated = await ReadAsync<List<IssueSummary>>(await _client.PatchAsJsonAsync($"{Issues}/bulk", new UpdateIssuesRequest(
            [new("PROJ-1", new UpdateIssueRequest(Title: "Renamed")), new(key, new UpdateIssueRequest(State: IssueState.Todo))]), Json.Options, Ct));

        var issue = updated.ShouldHaveSingleItem();
        (issue.Key, issue.Title, issue.State).ShouldBe((key, "Renamed", IssueState.Todo));
    }

    [Fact]
    public async Task This_one_in_voice_is_the_issue_an_old_key_shows()
    {
        var key = await CreateAsync("Imported");
        await AddAliasesAsync(_workspace.Id, ("PROJ-1", key));

        var heard = await ReadAsync<VoiceInterpretation>(await _client.PostAsJsonAsync($"{Ws}/voice/interpret",
            new VoiceInterpretRequest("this one is done", Issue: "proj-1"), Json.Options, Ct));

        heard.Operations.ShouldHaveSingleItem().Issue!.Key.ShouldBe(key);
    }

    [Fact]
    public async Task A_bare_number_in_voice_is_in_the_project_an_old_key_shows()
    {
        await ReadAsync<ProjectResponse>(await _client.PostAsJsonAsync($"{Ws}/projects", new CreateProjectRequest("OPS", "Operations"), Json.Options, Ct),
            HttpStatusCode.Created);
        var said = await CreateAsync("Said");
        await AddAliasesAsync(_workspace.Id, ("PROJ-1", await CreateAsync("Shown")));

        var heard = await ReadAsync<VoiceInterpretation>(await _client.PostAsJsonAsync($"{Ws}/voice/interpret",
            new VoiceInterpretRequest($"issue {said[4..]} is done", Issue: "PROJ-1"), Json.Options, Ct));

        heard.Operations.ShouldHaveSingleItem().Issue!.Key.ShouldBe(said);
    }

    [Fact]
    public async Task Another_workspaces_old_key_leads_nowhere()
    {
        await AddAliasesAsync(_workspace.Id, ("PROJ-1", await CreateAsync("Mine")));
        var (stranger, theirs, _) = await NewWorkspaceAsync("Other");

        await ShouldBeProblemAsync(await stranger.PatchAsJsonAsync($"/api/v1/workspaces/{theirs.Slug}/issues/PROJ-1", new UpdateIssueRequest(Title: "Theirs"), Json.Options, Ct),
            HttpStatusCode.NotFound, "issue_not_found");
    }

    [Fact]
    public async Task A_bulk_update_by_old_keys_takes_as_many_reads_however_many_issues()
    {
        var keys = new List<string>();
        for (var i = 1; i <= 12; i++)
        {
            keys.Add(await CreateAsync($"Imported {i}"));
        }

        await AddAliasesAsync(_workspace.Id, [.. keys.Select((k, i) => ($"PROJ-{i + 1}", k))]);
        var reads = new CountReads();
        await using var app = Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.ConfigureDbContext<KuproDbContext>(o => o.AddInterceptors(reads))));
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", KuproApiFactory.CreateJwt(_user));

        async Task<int> ReadsOfAsync(int from, int count, string title)
        {
            var before = reads.Commands.Count;
            (await client.PatchAsJsonAsync($"{Issues}/bulk", new UpdateIssuesRequest(
                [.. Enumerable.Range(from, count).Select(n => new IssueUpdate($"PROJ-{n}", new UpdateIssueRequest(Title: title)))]), Json.Options, Ct)).EnsureSuccessStatusCode();
            return reads.Commands.Count - before;
        }

        await ReadsOfAsync(1, 1, "Warm");
        var two = await ReadsOfAsync(1, 2, "Two");
        (await ReadsOfAsync(1, 12, "Twelve")).ShouldBe(two, string.Join("\n---\n", reads.Commands));
    }

    /// <summary>Longer than a Kupro key can be.</summary>
    private const string LongUrl = "https://dev.azure.com/acme/Web%20Shop/_workitems/edit/4568";

    private async Task<string> CreateAsync(string title, IssueType type = IssueType.Task) =>
        (await ReadAsync<IssueDetail>(await _client.PostAsJsonAsync(Issues, new CreateIssueRequest("KUP", title, type), Json.Options, Ct), HttpStatusCode.Created)).Key;

    private static async Task ShouldNameTheDeletionAsync(HttpResponseMessage response, HttpStatusCode status, string code, string key)
    {
        await ShouldBeProblemAsync(response, status, code);
        var problem = JsonElement.Parse(await response.Content.ReadAsStringAsync(Ct));
        problem.GetProperty("detail").GetString()!.ShouldContain($"{key} was deleted by ");
        problem.GetProperty("deletion").GetProperty("key").GetString().ShouldBe(key);
    }

    private sealed class CountReads : DbCommandInterceptor
    {
        public ConcurrentQueue<string> Commands { get; } = new();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.Ordinal))
            {
                Commands.Enqueue(command.CommandText);
            }

            return ValueTask.FromResult(result);
        }
    }
}
