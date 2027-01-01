using System.Net;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using Kupro.Api.Auth;
using Kupro.Api.Features.Attachments;
using Kupro.Api.Features.Imports;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Tokens;
using Kupro.Api.Features.Workspaces;
using Kupro.Import;
using Kupro.Import.Snapshot;
using Kupro.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Kupro.Tests.Features;

/// <summary>The import REST surface: the whole flow, who may use it, tenancy (task 023 Surfaces, ADR-009).</summary>
[Collection(nameof(StorageTests))]
public sealed class ImportsApiTests(PostgresFixture postgres, StorageFixture storage)
    : ApiTestBase(postgres, storage.Settings), IClassFixture<StorageFixture>
{
    private const string Csv = "Key,Title,Status,Assignee\nCSV-1,First,To Do,Sofie Larsen\nCSV-2,Second,Done,\n";

    [Fact]
    public async Task An_owner_uploads_maps_plans_runs_and_finishes_a_csv_import()
    {
        var (client, workspace, _) = await NewWorkspaceAsync("Imports");
        var url = $"/api/v1/workspaces/{workspace.Slug}/imports";

        var import = await ReadAsync<ImportResponse>(await client.PostAsJsonAsync(url, new CreateImportRequest(SourceKinds.Csv), Json.Options, Ct), HttpStatusCode.Created);
        import.HasToken.ShouldBeFalse();
        var upload = await ReadAsync<ImportUpload>(await client.PutAsync($"{url}/{import.Id}/source", new ByteArrayContent(Encoding.UTF8.GetBytes(Csv)), Ct));
        upload.Csv!.Rows.ShouldBe(2);
        upload.Csv.Columns.Key.ShouldBe("Key");

        var proposed = await GetAsync<ImportMappingResponse>(client, $"{url}/{import.Id}/mapping");
        proposed.Saved.ShouldBeFalse();
        var mapping = proposed.Mapping with { Projects = new Dictionary<string, ProjectTarget> { ["csv"] = new("CSV", "Spreadsheet") } };
        await ShouldBeProblemAsync(await client.PutAsJsonAsync($"{url}/{import.Id}/mapping",
            mapping with { Projects = new Dictionary<string, ProjectTarget> { ["csv"] = new("x", "Bad") } }, Json.Options, Ct), HttpStatusCode.BadRequest, "invalid_mapping");

        // An Epic's project: a key like any project's, not the source project's own, and not left out as well.
        foreach (var bad in new[]
        {
            mapping with { EpicProjects = new Dictionary<string, ProjectTarget> { ["1"] = new("x", "Bad") } },
            mapping with { EpicProjects = new Dictionary<string, ProjectTarget> { ["1"] = new("CSV", "Same key") } },
            mapping with { EpicProjects = new Dictionary<string, ProjectTarget> { ["1"] = new("ONE", "One") }, Scope = mapping.Scope with { SkipEpics = ["1"] } },
        })
        {
            await ShouldBeProblemAsync(await client.PutAsJsonAsync($"{url}/{import.Id}/mapping", bad, Json.Options, Ct), HttpStatusCode.BadRequest, "invalid_mapping");
        }
        var halfway = new ImportSetup("people", Effort: true);
        await ReadAsync<ImportMapping>(await client.PutAsJsonAsync($"{url}/{import.Id}/mapping", mapping with { Setup = halfway }, Json.Options, Ct));
        var saved = await GetAsync<ImportMappingResponse>(client, $"{url}/{import.Id}/mapping");
        saved.Saved.ShouldBeTrue();
        saved.Mapping.Setup.ShouldBe(halfway, "setup continues on another machine");

        var plan = await ReadAsync<ImportRunResponse>(await client.PostAsync($"{url}/{import.Id}/plan", null, Ct), HttpStatusCode.Accepted);
        var planned = await WaitAsync(client, $"{url}/{import.Id}/runs/{plan.Id}");
        planned.Plan!.Create.Count.ShouldBe(2);

        var run = await ReadAsync<ImportRunResponse>(await client.PostAsync($"{url}/{import.Id}/runs", null, Ct), HttpStatusCode.Accepted);
        var done = await WaitAsync(client, $"{url}/{import.Id}/runs/{run.Id}");
        done.Run.Counts!.Issues.ShouldBe(2);
        done.Report!.Conflicts.Count.ShouldBe(0);
        done.Report.Projects.ShouldBe([new ImportProjectSummary("CSV", Imported: 2, Reparented: 0, Conflicts: 0)]);
        (await GetAsync<IssueDetail>(client, $"/api/v1/workspaces/{workspace.Slug}/issues/CSV-2")).State.ShouldBe(IssueState.Done);

        (await GetAsync<List<ImportResponse>>(client, url)).Single().LastRun!.Id.ShouldBe(run.Id);
        (await GetAsync<List<ImportRunResponse>>(client, $"{url}/{import.Id}/runs")).Count.ShouldBe(2);
        (await GetAsync<List<ImportConflictResponse>>(client, $"{url}/{import.Id}/conflicts")).ShouldBeEmpty();
        await ShouldBeProblemAsync(await client.PutAsJsonAsync($"{url}/{import.Id}/auto-sync", new AutoSyncRequest(true), Json.Options, Ct), HttpStatusCode.BadRequest, "auto_sync_needs_token");

        var finished = await ReadAsync<ImportResponse>(await client.PostAsync($"{url}/{import.Id}/finish", null, Ct));
        finished.State.ShouldBe(ImportState.Finished);
        await ShouldBeProblemAsync(await client.PostAsync($"{url}/{import.Id}/runs", null, Ct), HttpStatusCode.Conflict, "import_closed");
    }

    [Fact]
    public async Task Only_owners_signed_in_as_people_reach_imports_and_only_in_their_workspace()
    {
        var (owner, workspace, _) = await NewWorkspaceAsync("Owned");
        var url = $"/api/v1/workspaces/{workspace.Slug}/imports";
        var import = await ReadAsync<ImportResponse>(await owner.PostAsJsonAsync(url, new CreateImportRequest(SourceKinds.Csv), Json.Options, Ct), HttpStatusCode.Created);

        var agent = await NewTokenAsync(owner, new CreateApiTokenRequest("bot", ApiTokenKind.Agent, "bot", null, workspace.Slug));
        using var viaAgent = Factory.CreateBearerClient(agent.Secret);
        (await viaAgent.GetAsync(url, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, "an agent token is refused, whoever made it");

        var member = TestUser.New("Ida");
        await ReadAsync<MemberResponse>(await owner.PostAsJsonAsync($"/api/v1/workspaces/{workspace.Slug}/members",
            new InviteMemberRequest(member.Email, WorkspaceRole.Member), Json.Options, Ct), HttpStatusCode.Created);
        using var memberClient = Factory.CreateUserClient(member);
        (await memberClient.PostAsync("/api/v1/invites/accept-all", null, Ct)).Dispose();
        var forbidden = await memberClient.GetAsync(url, Ct);
        forbidden.StatusCode.ShouldBeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);

        var (other, theirs, _) = await NewWorkspaceAsync("Theirs");
        await ShouldBeProblemAsync(await other.GetAsync($"/api/v1/workspaces/{theirs.Slug}/imports/{import.Id}", Ct), HttpStatusCode.NotFound, "import_not_found");
        await ShouldBeProblemAsync(await other.GetAsync($"{url}/{import.Id}", Ct), HttpStatusCode.NotFound, "workspace_not_found");
    }

    [Fact]
    public async Task Trello_authorize_link_carries_kupros_key_and_asks_read_only()
    {
        var (owner, workspace, _) = await NewWorkspaceAsync("TrelloLink");
        var url = $"/api/v1/workspaces/{workspace.Slug}/imports/trello-authorize";
        await ShouldBeProblemAsync(await owner.GetAsync(url, Ct), HttpStatusCode.ServiceUnavailable, "imports_unavailable");

        await using var withKey = Factory.WithWebHostBuilder(b => b.UseSetting("Imports:TrelloKey", "k&y"));
        using var bearer = withKey.CreateClient();
        bearer.DefaultRequestHeaders.Authorization = owner.DefaultRequestHeaders.Authorization;
        var link = await ReadAsync<TrelloAuthorizeLink>(await bearer.GetAsync(url, Ct));
        link.Url.ShouldStartWith("https://trello.com/1/authorize?");
        link.Url.ShouldContain("scope=read&");
        link.Url.ShouldEndWith("key=k%26y");
        link.Key.ShouldBe("k&y");
    }

    [Fact]
    public async Task Without_key_storage_a_token_import_answers_503()
    {
        var (owner, workspace, _) = await NewWorkspaceAsync("NoKeys");
        await using var noKeys = Factory.WithWebHostBuilder(b => b.UseSetting("KeyStorage:ServiceUrl", ""));
        using var bearer = noKeys.CreateClient();
        bearer.DefaultRequestHeaders.Authorization = owner.DefaultRequestHeaders.Authorization;

        await ShouldBeProblemAsync(await bearer.PostAsJsonAsync($"/api/v1/workspaces/{workspace.Slug}/imports",
            new CreateImportRequest(SourceKinds.Linear, Token: "lin_api_x"), Json.Options, Ct), HttpStatusCode.ServiceUnavailable, "imports_unavailable");
    }

    [Fact]
    public async Task The_cli_imports_a_csv_from_file_to_report_with_a_mapping_file_and_a_token_from_stdin()
    {
        var (client, workspace, _) = await NewWorkspaceAsync("Cli");
        var token = (await NewTokenAsync(client, new CreateApiTokenRequest("laptop", ApiTokenKind.Personal))).Secret;
        var csv = Path.GetTempFileName();
        var mappingFile = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(csv, Csv, Ct);
            var (exit, output, error) = await CliAsync(token, workspace.Slug, null, "import", "csv", csv);
            exit.ShouldBe(0, error);
            output.ShouldContain("2 rows");
            var id = (await GetAsync<List<ImportResponse>>(client, $"/api/v1/workspaces/{workspace.Slug}/imports")).Single().Id.ToString();

            (exit, output, error) = await CliAsync(token, workspace.Slug, null, "import", "mapping", id);
            exit.ShouldBe(0, error);
            var mapping = System.Text.Json.Nodes.JsonNode.Parse(output)!;
            mapping["projects"]!["csv"]!["key"] = "CLI";
            await File.WriteAllTextAsync(mappingFile, mapping.ToJsonString(), Ct);
            (exit, _, error) = await CliAsync(token, workspace.Slug, null, "import", "mapping", id, "--set", mappingFile);
            exit.ShouldBe(0, error);

            (exit, output, error) = await CliAsync(token, workspace.Slug, null, "import", "plan", id);
            exit.ShouldBe(0, error);
            output.ShouldContain("Create");
            (exit, output, error) = await CliAsync(token, workspace.Slug, null, "import", "run", id);
            exit.ShouldBe(0, error);
            output.ShouldContain("Created");
            (await GetAsync<IssueDetail>(client, $"/api/v1/workspaces/{workspace.Slug}/issues/CLI-1")).Title.ShouldBe("First");

            // The source key stays an alias: `kupro issue get` finds the issue by it.
            (exit, output, error) = await CliAsync(token, workspace.Slug, null, "issue", "get", "CSV-1");
            exit.ShouldBe(0, error);
            output.ShouldContain("CLI-1");
            output.ShouldContain("First");

            // A token never comes from an argument: here it is piped in, for a source Kupro can't read itself.
            (exit, _, error) = await CliAsync(token, workspace.Slug, "secret-from-stdin", "import", "create", "asana");
            exit.ShouldNotBe(0);
            error.ShouldContain("source_unsupported");
        }
        finally
        {
            File.Delete(csv);
            File.Delete(mappingFile);
        }
    }

    [Fact]
    public void A_person_uploads_one_import_file_at_a_time()
    {
        static HttpContext By(Guid user) => new DefaultHttpContext { User = new(new ClaimsIdentity([new Claim(KuproClaims.UserId, user.ToString())])) };
        using var limiter = PartitionedRateLimiter.Create<HttpContext, Guid>(new ImportUploadPolicy().GetPartition);
        var (one, other) = (Guid.NewGuid(), Guid.NewGuid());

        using var first = limiter.AttemptAcquire(By(one));
        first.IsAcquired.ShouldBeTrue();
        limiter.AttemptAcquire(By(one)).IsAcquired.ShouldBeFalse();
        limiter.AttemptAcquire(By(other)).IsAcquired.ShouldBeTrue();

        first.Dispose();
        limiter.AttemptAcquire(By(one)).IsAcquired.ShouldBeTrue();
    }

    [Fact]
    public async Task The_cli_imports_a_thousand_rows_and_its_plan_matches_what_the_run_writes()
    {
        var (client, workspace, _) = await NewWorkspaceAsync("CliThousand");
        var token = (await NewTokenAsync(client, new CreateApiTokenRequest("laptop", ApiTokenKind.Personal))).Secret;
        var csv = Path.GetTempFileName();
        var mappingFile = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(csv, ImportCommitTests.ThousandRowCsv(), Ct);
            await RunAsync("import", "csv", csv);
            var id = (await GetAsync<List<ImportResponse>>(client, $"/api/v1/workspaces/{workspace.Slug}/imports")).Single().Id.ToString();
            await File.WriteAllTextAsync(mappingFile, (await RunAsync("import", "mapping", id)).GetRawText(), Ct);
            await RunAsync("import", "mapping", id, "--set", mappingFile);

            var plan = (await RunAsync("import", "plan", id)).GetProperty("plan");
            var counts = (await RunAsync("import", "run", id)).GetProperty("run").GetProperty("counts");

            plan.GetProperty("create").GetProperty("count").GetInt32().ShouldBe(1000);
            counts.GetProperty("issues").GetInt32().ShouldBe(1000);
            counts.GetProperty("labels").GetInt32().ShouldBe(plan.GetProperty("labelsToCreate").GetInt32());

            // The source keys are aliases, whatever key the new project got.
            var row = await RunAsync("issue", "get", "CSV-500");
            row.GetProperty("title").GetString().ShouldBe("Row 500");
            row.GetProperty("parent").GetProperty("title").GetString().ShouldBe($"Row {(500 % 90) + 11}");
            row.GetProperty("labels").EnumerateArray().Select(l => l.GetString()).ShouldBe(["csv", "team-0"]);
            row.GetProperty("effort").GetDecimal().ShouldBe(500 % 8);
        }
        finally
        {
            File.Delete(csv);
            File.Delete(mappingFile);
        }

        async Task<System.Text.Json.JsonElement> RunAsync(params string[] args)
        {
            var (exit, output, error) = await CliAsync(token, workspace.Slug, null, [.. args, "--json"]);
            exit.ShouldBe(0, error);
            return System.Text.Json.JsonElement.Parse(output);
        }
    }

    [Fact]
    public async Task The_cli_plan_lists_the_milestones_and_a_mapping_file_can_turn_them_off_and_on_again()
    {
        var (client, workspace, _) = await NewWorkspaceAsync("Milestones");
        var token = (await NewTokenAsync(client, new CreateApiTokenRequest("laptop", ApiTokenKind.Personal))).Secret;
        var zip = Path.ChangeExtension(Path.GetTempFileName(), ".zip");
        var mappingFile = Path.GetTempFileName();
        try
        {
            await using (var file = File.Create(zip))
            {
                await FakeConnector.Sample().WriteSnapshotAsync(file, new ReadScope(), null, includeFiles: false, TimeProvider.System, Ct);
            }

            await RunAsync("import", "snapshot", zip);
            var id = (await GetAsync<List<ImportResponse>>(client, $"/api/v1/workspaces/{workspace.Slug}/imports")).Single().Id.ToString();

            // Printed and saved back unchanged, the default stays the default.
            var mapping = System.Text.Json.Nodes.JsonNode.Parse(await RunAsync("import", "mapping", id))!.AsObject();
            await SaveAsync();
            (await RunAsync("import", "plan", id)).ShouldContain("2025-04-01");

            mapping["milestoneVersions"] = new System.Text.Json.Nodes.JsonArray();
            await SaveAsync();
            (await RunAsync("import", "plan", id)).ShouldNotContain("Milestones");

            mapping.Remove("milestoneVersions");
            await SaveAsync();
            (await RunAsync("import", "plan", id)).ShouldContain("2025-04-01");

            async Task SaveAsync()
            {
                await File.WriteAllTextAsync(mappingFile, mapping.ToJsonString(), Ct);
                await RunAsync("import", "mapping", id, "--set", mappingFile);
            }
        }
        finally
        {
            File.Delete(zip);
            File.Delete(mappingFile);
        }

        async Task<string> RunAsync(params string[] args)
        {
            var (exit, output, error) = await CliAsync(token, workspace.Slug, null, args);
            exit.ShouldBe(0, error);
            return output;
        }
    }

    [Fact]
    public async Task The_cli_lists_epics_with_the_ids_the_mapping_takes_and_makes_them_projects()
    {
        var (client, workspace, _) = await NewWorkspaceAsync("CliEpics");
        var token = (await NewTokenAsync(client, new CreateApiTokenRequest("laptop", ApiTokenKind.Personal))).Secret;
        var csv = Path.GetTempFileName();
        var mappingFile = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(csv, "Key,Title,Status,Parent\nC-1,Webshop,To Do,\nC-2,Checkout,To Do,C-1\nC-3,Pay by card,To Do,C-2\nC-4,Call the bank,To Do,C-3\n", Ct);
            var (exit, output, error) = await CliAsync(token, workspace.Slug, null, "import", "csv", csv);
            exit.ShouldBe(0, error);
            var id = (await GetAsync<List<ImportResponse>>(client, $"/api/v1/workspaces/{workspace.Slug}/imports")).Single().Id.ToString();

            (_, output, _) = await CliAsync(token, workspace.Slug, null, "import", "mapping", id);
            var mapping = System.Text.Json.Nodes.JsonNode.Parse(output)!;
            await File.WriteAllTextAsync(mappingFile, output, Ct);
            (exit, _, error) = await CliAsync(token, workspace.Slug, null, "import", "mapping", id, "--set", mappingFile);
            exit.ShouldBe(0, error);
            (exit, output, error) = await CliAsync(token, workspace.Slug, null, "import", "plan", id);
            exit.ShouldBe(0, error);
            output.ShouldContain("C-1  Webshop (To Do, 3 items)");

            mapping["epicProjects"] = System.Text.Json.Nodes.JsonNode.Parse("""{ "C-1": { "key": "SHOP", "name": "Webshop" } }""");
            await File.WriteAllTextAsync(mappingFile, mapping.ToJsonString(), Ct);
            (exit, _, error) = await CliAsync(token, workspace.Slug, null, "import", "mapping", id, "--set", mappingFile);
            exit.ShouldBe(0, error);
            (exit, output, error) = await CliAsync(token, workspace.Slug, null, "import", "run", id);
            exit.ShouldBe(0, error);
            output.ShouldContain("SHOP: 4 imported, 0 re-parented");
        }
        finally
        {
            File.Delete(csv);
            File.Delete(mappingFile);
        }
    }

    [Fact]
    public async Task A_setup_nobody_finishes_is_deleted_with_its_file_and_an_import_with_issues_only_after_undo()
    {
        var (client, workspace, _) = await NewWorkspaceAsync("Cleanup");
        var token = (await NewTokenAsync(client, new CreateApiTokenRequest("laptop", ApiTokenKind.Personal))).Secret;
        var url = $"/api/v1/workspaces/{workspace.Slug}/imports";
        var files = Factory.Services.GetRequiredService<ObjectStorage>();
        async Task<Guid> UploadedAsync()
        {
            var id = (await ReadAsync<ImportResponse>(await client.PostAsJsonAsync(url, new CreateImportRequest(SourceKinds.Csv), Json.Options, Ct), HttpStatusCode.Created)).Id;
            await ReadAsync<ImportUpload>(await client.PutAsync($"{url}/{id}/source", new ByteArrayContent(Encoding.UTF8.GetBytes(Csv)), Ct));
            return id;
        }

        var draft = await UploadedAsync();
        (await files.ListAsync($"{workspace.Id}/imports/{draft}", Ct)).ShouldNotBeEmpty();
        (await GetAsync<ImportResponse>(client, $"{url}/{draft}")).Deletable.ShouldBeTrue();

        (await client.DeleteAsync($"{url}/{draft}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await files.ListAsync($"{workspace.Id}/imports/{draft}", Ct)).ShouldBeEmpty();
        await ShouldBeProblemAsync(await client.DeleteAsync($"{url}/{draft}", Ct), HttpStatusCode.NotFound, "import_not_found");

        var ran = await UploadedAsync();
        await ReadAsync<ImportMapping>(await client.PutAsJsonAsync($"{url}/{ran}/mapping", (await GetAsync<ImportMappingResponse>(client, $"{url}/{ran}/mapping")).Mapping, Json.Options, Ct));
        var run = await ReadAsync<ImportRunResponse>(await client.PostAsync($"{url}/{ran}/runs", null, Ct), HttpStatusCode.Accepted);
        (await WaitAsync(client, $"{url}/{ran}/runs/{run.Id}")).Run.State.ShouldBe(ImportRunState.Succeeded);
        (await GetAsync<List<ImportResponse>>(client, url)).Single().Deletable.ShouldBeFalse();
        await ShouldBeProblemAsync(await client.DeleteAsync($"{url}/{ran}", Ct), HttpStatusCode.Conflict, "import_has_records");

        (await ReadAsync<ImportUndoResult>(await client.PostAsync($"{url}/{ran}/undo", null, Ct))).Undone.ShouldBeTrue();
        (await files.ListAsync($"{workspace.Id}/imports/{ran}", Ct)).ShouldBeEmpty("an undone import keeps no customer data, the uploaded file included");
        (await GetAsync<ImportResponse>(client, $"{url}/{ran}")).Deletable.ShouldBeTrue();
        var (exit, output, error) = await CliAsync(token, workspace.Slug, null, "import", "delete", ran.ToString());
        exit.ShouldBe(0, output + error);
        (await GetAsync<List<ImportResponse>>(client, url)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Without_object_storage_an_empty_import_is_still_deleted()
    {
        var (owner, workspace, _) = await NewWorkspaceAsync("NoStorage");
        await using var noStorage = Factory.WithWebHostBuilder(b => b.UseSetting("Storage:ServiceUrl", ""));
        using var bearer = noStorage.CreateClient();
        bearer.DefaultRequestHeaders.Authorization = owner.DefaultRequestHeaders.Authorization;
        var url = $"/api/v1/workspaces/{workspace.Slug}/imports";
        var import = await ReadAsync<ImportResponse>(await bearer.PostAsJsonAsync(url, new CreateImportRequest(SourceKinds.Csv), Json.Options, Ct), HttpStatusCode.Created);

        (await bearer.DeleteAsync($"{url}/{import.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await GetAsync<List<ImportResponse>>(owner, url)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Finish_can_be_tried_again_when_storage_kept_the_file()
    {
        var (owner, workspace, _) = await NewWorkspaceAsync("Retry");
        var url = $"/api/v1/workspaces/{workspace.Slug}/imports";
        var import = await ReadAsync<ImportResponse>(await owner.PostAsJsonAsync(url, new CreateImportRequest(SourceKinds.Csv), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<ImportUpload>(await owner.PutAsync($"{url}/{import.Id}/source", new ByteArrayContent(Encoding.UTF8.GetBytes(Csv)), Ct));
        await using (var refusing = Factory.WithWebHostBuilder(b => b.UseSetting("Storage:SecretKey", "wrong")))
        {
            using var bearer = refusing.CreateClient();
            bearer.DefaultRequestHeaders.Authorization = owner.DefaultRequestHeaders.Authorization;
            (await bearer.PostAsync($"{url}/{import.Id}/finish", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        }

        (await GetAsync<ImportResponse>(owner, $"{url}/{import.Id}")).State.ShouldBe(ImportState.Active);

        (await owner.PostAsync($"{url}/{import.Id}/finish", null, Ct)).EnsureSuccessStatusCode();
        (await Factory.Services.GetRequiredService<ObjectStorage>().ListAsync($"{workspace.Id}/imports/{import.Id}", Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Every_import_endpoint_treats_another_workspaces_ids_as_missing()
    {
        var (bob, theirs, _) = await NewWorkspaceAsync("Bobs");
        var theirUrl = $"/api/v1/workspaces/{theirs.Slug}/imports";
        var theirImport = await ReadAsync<ImportResponse>(await bob.PostAsJsonAsync(theirUrl, new CreateImportRequest(SourceKinds.Csv), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<ImportUpload>(await bob.PutAsync($"{theirUrl}/{theirImport.Id}/source", new ByteArrayContent(Encoding.UTF8.GetBytes(Csv)), Ct));
        var mapping = (await GetAsync<ImportMappingResponse>(bob, $"{theirUrl}/{theirImport.Id}/mapping")).Mapping;
        await ReadAsync<ImportMapping>(await bob.PutAsJsonAsync($"{theirUrl}/{theirImport.Id}/mapping", mapping, Json.Options, Ct));
        var theirRun = await ReadAsync<ImportRunResponse>(await bob.PostAsync($"{theirUrl}/{theirImport.Id}/plan", null, Ct), HttpStatusCode.Accepted);

        var (alice, mine, _) = await NewWorkspaceAsync("Alices");
        var url = $"/api/v1/workspaces/{mine.Slug}/imports";
        var myImport = await ReadAsync<ImportResponse>(await alice.PostAsJsonAsync(url, new CreateImportRequest(SourceKinds.Csv), Json.Options, Ct), HttpStatusCode.Created);
        var other = $"{url}/{theirImport.Id}";
        HttpContent Body(object body) => JsonContent.Create(body, options: Json.Options);

        var requests = new (HttpMethod Method, string Url, HttpContent? Body)[]
        {
            (HttpMethod.Get, other, null),
            (HttpMethod.Put, $"{other}/source", new ByteArrayContent(Encoding.UTF8.GetBytes(Csv))),
            (HttpMethod.Get, $"{other}/source", null),
            (HttpMethod.Get, $"{other}/mapping", null),
            (HttpMethod.Put, $"{other}/mapping", Body(mapping)),
            (HttpMethod.Post, $"{other}/plan", null),
            (HttpMethod.Post, $"{other}/runs", null),
            (HttpMethod.Get, $"{other}/runs", null),
            (HttpMethod.Get, $"{other}/runs/{theirRun.Id}", null),
            (HttpMethod.Get, $"{url}/{myImport.Id}/runs/{theirRun.Id}", null),
            (HttpMethod.Put, $"{other}/auto-sync", Body(new AutoSyncRequest(true))),
            (HttpMethod.Put, $"{other}/token", Body(new ImportTokenRequest("t"))),
            (HttpMethod.Get, $"{other}/conflicts", null),
            (HttpMethod.Post, $"{other}/conflicts/{Guid.NewGuid()}/resolve", Body(new ResolveConflictRequest(true))),
            (HttpMethod.Get, $"{other}/undo", null),
            (HttpMethod.Post, $"{other}/undo", null),
            (HttpMethod.Post, $"{other}/finish", null),
            (HttpMethod.Delete, other, null),
        };

        foreach (var (method, path, body) in requests)
        {
            using var response = await alice.SendAsync(new HttpRequestMessage(method, path) { Content = body }, Ct);
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound, $"{method} {path}");
        }

        (await GetAsync<List<ImportResponse>>(alice, url)).Select(i => i.Id).ShouldBe([myImport.Id]);
        (await GetAsync<ImportResponse>(bob, $"{theirUrl}/{theirImport.Id}")).State.ShouldBe(ImportState.Active, "nothing Alice sent reached Bob's import");
    }

    [Fact]
    public async Task The_cli_reads_jira_locally_and_uploads_a_snapshot_so_the_token_stays_on_the_machine()
    {
        var (client, workspace, _) = await NewWorkspaceAsync("Local");
        var token = (await NewTokenAsync(client, new CreateApiTokenRequest("laptop", ApiTokenKind.Personal))).Secret;
        var jira = JiraConnectorTests.Cloud();
        var url = $"/api/v1/workspaces/{workspace.Slug}/imports";
        var zip = Path.Combine(Path.GetTempPath(), $"kupro-test-{Guid.NewGuid():N}.zip");
        try
        {
            // --out writes the ZIP and stops: nothing reaches Kupro.
            var (exit, output, error) = await CliAsync(token, workspace.Slug, FakeJira.CloudToken, jira, "import", "jira", "--local", "--url", jira.SiteUrl, "--project", "web", "--out", zip);
            exit.ShouldBe(0, error);
            output.ShouldContain("kupro import snapshot");
            new FileInfo(zip).Length.ShouldBeGreaterThan(0);
            (await GetAsync<List<ImportResponse>>(client, url)).ShouldBeEmpty();

            (exit, output, error) = await CliAsync(token, workspace.Slug, FakeJira.CloudToken, jira, "import", "jira", "--local", "--url", jira.SiteUrl, "--project", "WEB");
            exit.ShouldBe(0, error);
            var import = (await GetAsync<List<ImportResponse>>(client, url)).ShouldHaveSingleItem();
            import.SourceKind.ShouldBe(SourceKinds.Snapshot);
            import.HasToken.ShouldBeFalse("the Jira token never left the CLI");
            output.ShouldContain($"Import {import.Id}");

            // The ZIP carries the attachment bytes, so the run never calls Jira.
            var proposed = (await GetAsync<ImportMappingResponse>(client, $"{url}/{import.Id}/mapping")).Mapping;
            await ReadAsync<ImportMapping>(await client.PutAsJsonAsync($"{url}/{import.Id}/mapping", proposed, Json.Options, Ct));
            var before = jira.Requests.Count;
            (exit, output, error) = await CliAsync(token, workspace.Slug, null, (HttpMessageHandler?)null, "import", "plan", import.Id.ToString());
            exit.ShouldBe(0, error);
            output.ShouldContain("Create");
            jira.Requests.Count.ShouldBe(before);

            // A re-run uploads to the same import.
            (exit, _, error) = await CliAsync(token, workspace.Slug, FakeJira.CloudToken, jira, "import", "jira", "--local", "--url", jira.SiteUrl, "--import", import.Id.ToString());
            exit.ShouldBe(0, error);
            (await GetAsync<List<ImportResponse>>(client, url)).ShouldHaveSingleItem();

            (exit, _, error) = await CliAsync(token, workspace.Slug, FakeJira.CloudToken, jira, "import", "jira", "--local", "--url", jira.SiteUrl, "--project", "NOPE");
            exit.ShouldNotBe(0);
            error.ShouldContain("no project NOPE");
            (exit, _, error) = await CliAsync(token, workspace.Slug, FakeJira.CloudToken, jira, "import", "jira", "--url", jira.SiteUrl, "--project", "WEB");
            exit.ShouldNotBe(0);
            error.ShouldContain("go with --local");
        }
        finally
        {
            File.Delete(zip);
        }
    }

    [Fact]
    public async Task The_cli_reads_monday_only_once_every_column_question_is_answered()
    {
        var (client, workspace, _) = await NewWorkspaceAsync("Columns");
        var token = (await NewTokenAsync(client, new CreateApiTokenRequest("laptop", ApiTokenKind.Personal))).Secret;
        var monday = MondayConnectorTests.WithBugs(MondayConnectorTests.Sample());
        var zip = Path.Combine(Path.GetTempPath(), $"kupro-test-{Guid.NewGuid():N}.zip");
        try
        {
            var (exit, _, error) = await CliAsync(token, workspace.Slug, FakeMonday.Token, monday, "import", "monday", "--local", "--out", zip);
            exit.ShouldNotBe(0);
            error.ShouldContain("Bugs has more than one column that could be its status (Severity, Workflow)");
            error.ShouldContain("--column \"Bugs:people=Developer\"");

            (exit, _, error) = await CliAsync(token, workspace.Slug, FakeMonday.Token, monday, "import", "monday", "--local", "--out", zip, "--column", "Bugs:status=Hours");
            exit.ShouldNotBe(0);
            error.ShouldContain("Bugs's status can be Severity, Workflow");

            (exit, _, error) = await CliAsync(token, workspace.Slug, FakeMonday.Token, monday, "import", "monday", "--local", "--out", zip,
                "--column", "bugs:status=workflow", "--column", "Bugs:people=Tester");
            exit.ShouldBe(0, error);
            await using var file = File.OpenRead(zip);
            await using var snapshot = await SnapshotReader.OpenAsync(file, Ct);
            (await snapshot.ReadItemsAsync(Ct).SingleAsync(i => i.Id == "140", Ct)).ShouldSatisfyAllConditions(i => i.Status.ShouldBe("Fixed"), i => i.Assignee.ShouldBe("6"));
        }
        finally
        {
            File.Delete(zip);
        }
    }

    private Task<(int Exit, string Output, string Error)> CliAsync(string token, string workspace, string? stdin, params string[] args) =>
        CliAsync(token, workspace, stdin, null, args);

    private async Task<(int Exit, string Output, string Error)> CliAsync(string token, string workspace, string? stdin, HttpMessageHandler? source, params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var config = new Kupro.Cli.CliConfig { InMemory = true, Url = "http://localhost", Token = token, Workspace = workspace };
        Kupro.Cli.Cli.Runtime.Value = new Kupro.Cli.CliRuntime(config, stdout, stderr, Factory.Server.CreateHandler(), false, stdin is null ? null : new StringReader(stdin), SourceTransport: source);
        var exit = await Kupro.Cli.Cli.BuildRoot().Parse(args).InvokeAsync(new System.CommandLine.InvocationConfiguration { Error = stderr, Output = stdout }, Ct);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private static async Task<ImportRunDetail> WaitAsync(HttpClient client, string url)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (true)
        {
            var detail = await GetAsync<ImportRunDetail>(client, url);
            if (detail.Run.State is ImportRunState.Succeeded or ImportRunState.Failed)
            {
                detail.Run.State.ShouldBe(ImportRunState.Succeeded, detail.Run.Error);
                return detail;
            }

            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, "the run didn't finish in time");
            await Task.Delay(20, Ct);
        }
    }
}
