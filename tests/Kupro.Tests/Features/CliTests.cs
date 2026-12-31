using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kupro.Api.Features.Comments;
using Kupro.Api.Features.Decisions;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Tokens;
using Kupro.Api.Features.Workspaces;
using Kupro.Cli;
using Kupro.Tests.Infrastructure;
using CliApp = Kupro.Cli.Cli;

namespace Kupro.Tests.Features;

/// <summary>
/// Runs the real CLI command tree in-process against the test API (task 005 acceptance: an agent can create, update
/// and close an issue using only the CLI).
/// </summary>
public sealed class CliTests(PostgresFixture postgres) : ApiTestBase(postgres)
{
    private string _token = null!;
    private string _workspace = null!;
    private HttpClient _owner = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        var (client, workspace, _) = await NewWorkspaceAsync();
        _workspace = workspace.Slug;
        _owner = client;
        await ReadAsync<ProjectResponse>(await client.PostAsJsonAsync($"/api/v1/workspaces/{_workspace}/projects",
            new CreateProjectRequest("CLI", "CLI project"), Json.Options, Ct), HttpStatusCode.Created);
        _token = (await NewTokenAsync(client, new("cli", ApiTokenKind.Agent, "cli-agent", null, _workspace))).Secret;
    }

    [Fact]
    public async Task Agent_creates_updates_and_closes_an_issue_with_only_the_cli()
    {
        var created = await RunJsonAsync("issue", "create", "--project", "cli", "--title", "Ship the CLI",
            "--type", "task", "--priority", "high", "--label", "cli", "--effort", "3h");
        var key = created.GetProperty("key").GetString()!;
        key.ShouldBe("CLI-1");
        (!created.TryGetProperty("assignee", out var assignee) || assignee.ValueKind == JsonValueKind.Null).ShouldBeTrue();

        var updated = await RunJsonAsync("issue", "update", key, "--state", "in-progress", "--add-label", "bug", "--effort", "none");
        updated.GetProperty("state").GetString().ShouldBe("inProgress");
        updated.GetProperty("labels").EnumerateArray().Select(l => l.GetString()).ShouldBe(["bug", "cli"]);
        (!updated.TryGetProperty("effort", out var effort) || effort.ValueKind == JsonValueKind.Null).ShouldBeTrue();

        var closed = await RunJsonAsync("issue", "close", key);
        closed.GetProperty("state").GetString().ShouldBe("done");

        var list = await RunJsonAsync("issue", "list", "--state", "done");
        list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()).ShouldBe([key]);
    }

    [Fact]
    public async Task A_stale_description_file_is_refused_with_a_diff_and_versions_can_be_read()
    {
        await _owner.PostAsJsonAsync($"/api/v1/workspaces/{_workspace}/issues", new { project = "CLI", title = "Spec", description = "one\ntwo" }, Json.Options, Ct);
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, "one\n2", Ct);
            (await RunJsonAsync("issue", "update", "CLI-1", "--description-file", file, "--if-version", "1")).GetProperty("version").GetInt32().ShouldBe(2);

            var (exit, _, error) = await RunAsync(json: false, "issue", "update", "CLI-1", "--description-file", file, "--if-version", "1");

            exit.ShouldBe(1);
            error.ShouldContain("description_changed");
            error.ShouldContain("-two\n+2");
        }
        finally
        {
            File.Delete(file);
        }

        (await RunAsync(json: false, "issue", "diff", "CLI-1", "--from", "1")).Out.ShouldContain("-two\n+2");
        (await RunAsync(json: false, "issue", "diff", "CLI-1", "--from", "2")).Out.ShouldContain("No difference");
        (await RunJsonAsync("issue", "version", "CLI-1", "1")).GetProperty("description").GetString().ShouldBe("one\ntwo");
    }

    [Fact]
    public async Task Decisions_are_proposed_from_a_file_and_decided_by_a_person_not_an_agent()
    {
        await RunJsonAsync("issue", "create", "--project", "cli", "--title", "Spec");
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, """
                { "items": [{ "question": "Where?", "whyItMatters": "Hard to move.",
                    "options": [{ "title": "Postgres", "gives": "One part", "costs": "Slower" }, { "title": "Redis", "gives": "Fast", "costs": "One more part" }],
                    "proposal": { "option": "A", "reason": "Simple" } }] }
                """, Ct);
            (await RunJsonAsync("issue", "decision", "propose", "CLI-1", "--file", file))[0].GetProperty("number").GetString().ShouldBe("D1");
            await File.WriteAllTextAsync(file, """{ "revisitIf": "It gets slow" }""", Ct);
            (await RunAsync(json: false, "issue", "decision", "update", "CLI-1", "D1", "--file", file)).Out.ShouldContain("Updated CLI-1 D1 (open)");
        }
        finally
        {
            File.Delete(file);
        }

        (await RunAsync(json: false, "issue", "update", "CLI-1", "--state", "in-progress")).Out.ShouldContain("1 open decision: kupro issue decision list CLI-1");
        (await RunAsync(json: false, "issue", "move", "CLI-1", "--state", "in-progress")).Out.ShouldContain("1 open decision: kupro issue decision list CLI-1");
        var moved = await RunJsonAsync("issue", "move", "CLI-1", "--state", "in-progress");
        (moved.GetProperty("key").GetString(), moved.GetProperty("openDecisions").GetInt32()).ShouldBe(("CLI-1", 1));
        (await RunJsonAsync("issue", "move", "CLI-1", "--state", "todo")).TryGetProperty("openDecisions", out _).ShouldBeFalse();
        var unread = await RunAsync(json: false, null, new FailTheRead(Factory.Server.CreateHandler()), "issue", "move", "CLI-1", "--state", "in-progress");
        (unread.Exit, unread.Out.Trim()).ShouldBe((0, "Moved CLI-1 to in-progress."));
        unread.Error.ShouldContain("its open decisions and findings couldn't be read");
        (await RunAsync(json: false, "issue", "delete", "CLI-1", "--dry-run")).Out.ShouldMatch(@"Decisions\W+1");
        (await RunJsonAsync("issue", "search", "decision:open")).GetProperty("items").GetArrayLength().ShouldBe(1);
        var (exit, _, error) = await RunAsync(json: false, "issue", "decision", "decide", "CLI-1", "D1", "--option", "A", "--reason", "Simple");
        exit.ShouldBe(1);
        error.ShouldContain("decision_not_human");

        _token = (await NewTokenAsync(_owner, new("mine", ApiTokenKind.Personal, null, null, _workspace))).Secret;
        (await RunAsync(json: false, "issue", "decision", "decide", "CLI-1", "D1", "--option", "a", "--reason", "Simple", "--if-version", "1")).Out.ShouldContain("Decided CLI-1 D1: Postgres");
        var list = (await RunAsync(json: false, "issue", "decision", "list", "CLI-1")).Out;
        list.ShouldContain("CLI-1 D1 [decided, version 1] Where?");
        list.ShouldContain("Costs: One more part");
        list.ShouldContain("Outcome: A: Postgres. Simple");
        (await RunAsync(json: false, "issue", "get", "CLI-1")).Out.ShouldContain("D1 [decided] Where? -> Postgres. Simple");
        (await RunAsync(json: false, "issue", "activity", "CLI-1")).Out.ShouldContain("decided D1: Postgres");
        (await RunJsonAsync("issue", "decision", "reopen", "CLI-1", "D1")).GetProperty("state").GetString().ShouldBe("open");
    }

    [Fact]
    public async Task A_spec_is_reviewed_from_the_terminal()
    {
        await RunJsonAsync("issue", "create", "--project", "cli", "--title", "Spec", "--description", "It is fast");
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, """
                { "version": 1, "summary": "Read it all.", "findings": [
                    { "quote": "is fast", "decision": null, "code": [], "blocking": true, "body": "How fast?" },
                    { "quote": null, "decision": null, "code": [], "blocking": false, "body": "Nothing on errors." }] }
                """, Ct);
            (await RunAsync(json: false, "issue", "review", "CLI-1", "--submit", file)).Out.ShouldContain("Reviewed CLI-1 at version 1: 2 findings (1 blocking).");
            await File.WriteAllTextAsync(file, """{ "version": 1, "summary": "Hm.", "findings": [{ "quote": "is slow", "blocking": false, "body": "Made up." }] }""", Ct);
            var (exit, _, error) = await RunAsync(json: false, "issue", "review", "CLI-1", "--submit", file);
            exit.ShouldBe(1);
            error.ShouldContain("quote_not_found");
        }
        finally
        {
            File.Delete(file);
        }

        (await RunAsync(json: false, "issue", "get", "CLI-1")).Out.ShouldContain("at version 1; 2 findings (1 blocking) unresolved");
        (await RunAsync(json: false, "issue", "update", "CLI-1", "--state", "in-progress")).Out.ShouldContain("1 blocking finding: kupro issue review CLI-1");
        var moved = await RunJsonAsync("issue", "move", "CLI-1", "--state", "in-progress");
        moved.GetProperty("blockingFindings").GetInt32().ShouldBe(1);
        moved.TryGetProperty("openDecisions", out _).ShouldBeFalse();

        // Markdown also when piped, which is where an agent reads it; JSON has to be asked for.
        var document = (await RunAsync(json: true, "issue", "review", "CLI-1", "--since", "1")).Out;
        document.ShouldStartWith("# Review of CLI-1: Spec");
        document.ShouldContain("## Changed since version 1");
        (await RunJsonAsync("issue", "review", "CLI-1", "--json")).GetProperty("version").GetInt32().ShouldBe(1);

        var activity = (await RunAsync(json: false, "issue", "activity", "CLI-1")).Out;
        activity.ShouldContain("reviewed version 1");
        activity.ShouldContain("found in version 1 [blocking] about \"is fast\"");
        var id = (await RunJsonAsync("issue", "activity", "CLI-1")).EnumerateArray()
            .Single(i => i.TryGetProperty("body", out var body) && body.ValueEquals("How fast?")).GetProperty("id").GetString()!;
        (await RunJsonAsync("comment", "resolve", id, "--reply", "Under 100 ms")).GetProperty("finding").GetProperty("resolved").GetProperty("reply").GetString().ShouldBe("Under 100 ms");
        (await RunAsync(json: false, "issue", "activity", "CLI-1")).Out.ShouldContain("[blocking] [resolved]");
        (await RunAsync(json: false, "comment", "reopen", id)).Out.ShouldContain("Reopened the finding on CLI-1.");
        (await RunAsync(json: false, "issue", "review")).Error.ShouldContain("Which issue?");
        (await RunAsync(json: false, "issue", "review", "CLI-1", "--schema")).Error.ShouldContain("one thing at a time");
        (await RunAsync(json: false, "issue", "review", "CLI-1", "--submit", "r.json", "--since", "1")).Error.ShouldContain("one thing at a time");
    }

    /// <summary>
    /// The schema an agent's structured output follows, against the request it becomes. Strict ones (codex, the Claude Agent
    /// SDK) want every property required and no others.
    /// </summary>
    [Fact]
    public async Task The_review_schema_matches_the_request()
    {
        var schema = JsonNode.Parse((await RunAsync(json: true, "issue", "review", "--schema")).Out)!;

        Matches(schema, typeof(SubmitReviewRequest));
        Matches(schema["properties"]!["findings"]!["items"]!, typeof(FindingRequest));
        Matches(schema["properties"]!["findings"]!["items"]!["properties"]!["code"]!["items"]!, typeof(CodeReference));

        static void Matches(JsonNode node, Type request)
        {
            var names = node["properties"]!.AsObject().Select(p => p.Key).ToList();
            names.ShouldBe(request.GetConstructors()[0].GetParameters().Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name!)), ignoreOrder: true);
            node["required"]!.AsArray().Select(r => r!.GetValue<string>()).ShouldBe(names, ignoreOrder: true);
            node["additionalProperties"]!.GetValue<bool>().ShouldBeFalse();
        }
    }

    [Fact]
    public async Task Issue_list_keeps_only_the_fields_asked_for()
    {
        await RunJsonAsync("issue", "create", "--project", "cli", "--title", "Rød grød");

        var list = await RunJsonAsync("issue", "list", "--fields", "key,title");
        var row = list.GetProperty("items").EnumerateArray().ShouldHaveSingleItem();
        row.EnumerateObject().Select(p => p.Name).ShouldBe(["key", "title"], ignoreOrder: true);
        row.GetProperty("title").GetString().ShouldBe("Rød grød");

        var (exit, _, error) = await RunAsync(json: true, "issue", "list", "--fields", "nope");
        exit.ShouldNotBe(0);
        error.ShouldContain("nope");
    }

    [Fact]
    public async Task Plan_summary_view_leaves_out_cards()
    {
        await RunJsonAsync("issue", "create", "--project", "cli", "--title", "Epic", "--type", "epic");

        var full = await RunJsonAsync("plan");
        var summary = await RunJsonAsync("plan", "--view", "summary");

        full.GetProperty("projects")[0].GetProperty("cards").GetArrayLength().ShouldBe(1);
        summary.GetProperty("projects")[0].GetProperty("cards").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Create_many_reads_a_json_file_with_batch_parent_references()
    {
        var file = Path.GetTempFileName();
        await File.WriteAllTextAsync(file, """
            { "issues": [
              { "project": "CLI", "title": "Epic", "type": "epic" },
              { "project": "CLI", "title": "Child", "parent": "#0" } ] }
            """, Ct);

        var (exit, output, error) = await RunAsync(json: true, "issue", "create-many", "--file", file);

        exit.ShouldBe(0, error);
        var created = JsonElement.Parse(output);
        created.GetArrayLength().ShouldBe(2);
        created[1].GetProperty("parentKey").GetString().ShouldBe(created[0].GetProperty("key").GetString());
    }

    [Fact]
    public async Task Sprint_cycle_with_only_the_cli()
    {
        var one = await RunJsonAsync("sprint", "create", "-p", "CLI", "--name", "One", "--start", "2027-01-04", "--end", "2027-01-15");
        await RunJsonAsync("sprint", "create", "-p", "CLI", "--name", "Two", "--start", "2027-01-18", "--end", "2027-01-29");
        var id = one.GetProperty("id").GetString()!;
        await RunJsonAsync("sprint", "start", id);
        var issue = await RunJsonAsync("issue", "create", "-p", "CLI", "-t", "Sprint work", "--sprint", "active", "--effort", "2");
        await RunJsonAsync("issue", "create", "-p", "CLI", "-t", "Dropped", "--sprint", "active", "--effort", "9", "--state", "canceled");
        (await RunJsonAsync("sprint", "list", "-p", "CLI"))[0].GetProperty("effort").GetDecimal().ShouldBe(2m, "canceled work counts nowhere");

        var closed = await RunJsonAsync("sprint", "close", id);

        closed.GetProperty("moved").GetInt32().ShouldBe(1);
        closed.GetProperty("movedTo").GetProperty("name").GetString().ShouldBe("Two");
        var list = await RunJsonAsync("issue", "list", "--sprint", closed.GetProperty("movedTo").GetProperty("id").GetString()!);
        list.GetProperty("items")[0].GetProperty("key").GetString().ShouldBe(issue.GetProperty("key").GetString());

        var oops = (await RunJsonAsync("sprint", "create", "-p", "CLI", "--name", "Oops", "--start", "2027-02-01", "--end", "2027-02-12")).GetProperty("id").GetString()!;
        var deleted = await RunAsync(false, "sprint", "delete", oops);
        (deleted.Exit, deleted.Out.Trim()).ShouldBe((0, "Deleted."), deleted.Error);
        (await RunJsonAsync("sprint", "list", "-p", "CLI")).EnumerateArray().Select(s => s.GetProperty("name").GetString()).ShouldBe(["One", "Two"]);
    }

    [Fact]
    public async Task Sprint_close_with_outcomes_review_and_burndown_with_only_the_cli()
    {
        await RunJsonAsync("sprint", "create", "-p", "CLI", "--name", "One", "--start", "2027-01-04", "--end", "2027-01-15");
        var sprints = await RunJsonAsync("sprint", "list", "-p", "CLI");
        var one = sprints[0].GetProperty("id").GetString()!;
        var two = (await RunJsonAsync("sprint", "create", "-p", "CLI", "--name", "Two", "--start", "2027-01-18", "--end", "2027-01-29")).GetProperty("id").GetString()!;
        await RunJsonAsync("sprint", "start", one);
        string Key(JsonElement issue) => issue.GetProperty("key").GetString()!;
        var split = Key(await RunJsonAsync("issue", "create", "-p", "CLI", "-t", "Half done", "--sprint", "active", "--effort", "8"));
        var carry = Key(await RunJsonAsync("issue", "create", "-p", "CLI", "-t", "Carried", "--sprint", "active", "--effort", "2"));
        var backlog = Key(await RunJsonAsync("issue", "create", "-p", "CLI", "-t", "Later", "--sprint", "active", "--effort", "1"));
        var cancel = Key(await RunJsonAsync("issue", "create", "-p", "CLI", "-t", "Dropped", "--sprint", "active", "--effort", "1"));
        var done = Key(await RunJsonAsync("issue", "create", "-p", "CLI", "-t", "Finished", "--sprint", "active", "--effort", "1"));

        var review = await RunJsonAsync("sprint", "review", "active", "-p", "CLI");
        review.GetProperty("unfinished").GetArrayLength().ShouldBe(5);

        var closed = await RunJsonAsync("sprint", "close", "active", "-p", "CLI", "--to", two, "--split", $"{split}=3",
            "--backlog", backlog, "--cancel", cancel, "--done", done, "--start-next");

        closed.GetProperty("moved").GetInt32().ShouldBe(3);
        closed.GetProperty("started").GetProperty("name").GetString().ShouldBe("Two");
        closed.GetProperty("splits")[0].GetProperty("original").GetString().ShouldBe(split);
        var list = await RunJsonAsync("issue", "list", "--sprint", two);
        list.GetProperty("items").EnumerateArray().Select(Key).ShouldContain(carry);

        var burndown = await RunJsonAsync("sprint", "burndown", one, "--by", "assignee");
        burndown.GetProperty("assignees").EnumerateArray().ShouldNotBeEmpty();

        var (exit, output, _) = await RunAsync(json: false, "sprint", "review", one);
        exit.ShouldBe(0);
        output.ShouldContain(carry);
        output.ShouldContain("Completed:");
        (exit, output, _) = await RunAsync(json: false, "sprint", "burndown", one);
        exit.ShouldBe(0);
        output.ShouldContain("REMAINING");
    }

    [Fact]
    public void Sparkline_scales_to_the_highest_value_and_leaves_days_without_data_blank()
    {
        Kupro.Cli.Commands.SprintCommands.Sparkline([8, 4, 0, null]).ShouldBe("█▅▁ ");
        Kupro.Cli.Commands.SprintCommands.Sparkline([0, 0]).ShouldBe("▁▁");
    }

    [Fact]
    public async Task Capacity_and_plan_with_only_the_cli()
    {
        var steps = await RunJsonAsync("capacity", "set", "CLI", "3@2027-01", "5@2027-07");
        steps.GetArrayLength().ShouldBe(2);
        await RunJsonAsync("milestone", "create", "--name", "GA", "--date", "2027-06-30");
        await RunJsonAsync("issue", "create", "-p", "CLI", "-t", "Feature A", "--type", "feature", "--effort", "100", "--start", "2027-01-04", "--due", "2027-02-26");

        var plan = await RunJsonAsync("plan", "--from", "2027-01", "--to", "2027-08");

        plan.GetProperty("totals").GetArrayLength().ShouldBe(8);
        plan.GetProperty("totals")[6].GetProperty("supplyPeople").GetDecimal().ShouldBe(5m);
        plan.GetProperty("milestones")[0].GetProperty("name").GetString().ShouldBe("GA");
    }

    [Fact]
    public async Task What_is_open_for_a_milestone_with_only_the_cli()
    {
        await RunJsonAsync("milestone", "create", "--name", "Workshop", "--date", "2027-01-31");
        var feature = (await RunJsonAsync("issue", "create", "-p", "CLI", "-t", "Feature", "--type", "feature")).GetProperty("key").GetString()!;
        await RunJsonAsync("issue", "create", "-p", "CLI", "-t", "Slides", "--parent", feature, "--effort", "8", "--due", "2027-01-20");
        await RunJsonAsync("issue", "create", "-p", "CLI", "-t", "Some day", "--parent", feature);
        var late = (await RunJsonAsync("issue", "create", "-p", "CLI", "-t", "Late feature", "--type", "feature")).GetProperty("key").GetString()!;
        var lateTask = (await RunJsonAsync("issue", "create", "-p", "CLI", "-t", "Late task", "--parent", late, "--due", "2020-01-01")).GetProperty("key").GetString()!;

        (await RunAsync(json: false, "plan", "--from", "2027-01", "--to", "2027-03")).Out.ShouldContain($"! {late}: 1 task overdue");
        await RunJsonAsync("issue", "update", lateTask, "--state", "canceled");

        var plan = (await RunAsync(json: false, "plan", "--from", "2027-01", "--to", "2027-03")).Out;
        plan.ShouldNotContain($"! {late}:");
        plan.ShouldContain("Workshop, 2027-01-31: 1 open, 8 h");
        plan.ShouldContain($"! {feature}: 1 task due by Workshop still open");
        plan.ShouldContain($"! {feature}: some tasks undated");

        var list = (await RunAsync(json: false, "issue", "list", "-q", "due:<=milestone:\"Workshop\"")).Out;
        list.ShouldContain("Slides");
        list.ShouldNotContain("Some day");
    }

    [Fact]
    public async Task Budget_with_only_the_cli()
    {
        var saved = await RunJsonAsync("budget", "set", "cli", "11000", "--from", "2027-01-01", "--to", "2031-12-31");
        saved.GetProperty("hours").GetDecimal().ShouldBe(11_000m);

        var (exit, output, _) = await RunAsync(json: false, "project", "get", "CLI");
        exit.ShouldBe(0);
        output.ShouldContain("11000 h, 2027-01-01 to 2031-12-31");
        (await RunAsync(json: false, "plan")).Out.ShouldContain("CLI: budget 11000 h");

        (await RunAsync(json: false, "budget", "clear", "CLI")).Exit.ShouldBe(0);
        (await RunAsync(json: false, "plan")).Out.ShouldNotContain("budget");
    }

    [Fact]
    public async Task Table_output_lists_issues_for_people()
    {
        await RunAsync(json: true, "issue", "create", "-p", "CLI", "-t", "Readable row");

        var (exit, output, _) = await RunAsync(json: false, "issue", "list");

        exit.ShouldBe(0);
        output.ShouldContain("KEY");
        output.ShouldContain("Readable row");
    }

    [Fact]
    public async Task Api_errors_print_the_stable_code_and_exit_1()
    {
        var (exit, _, error) = await RunAsync(json: true, "issue", "get", "CLI-999");

        exit.ShouldBe(1);
        error.ShouldContain("issue_not_found");
    }

    [Fact]
    public async Task Bad_enum_values_are_usage_errors()
    {
        var (exit, _, error) = await RunAsync(json: true, "issue", "list", "--state", "sleeping");

        exit.ShouldNotBe(0);
        error.ShouldContain("in-progress");
    }

    [Fact]
    public async Task Mcp_bridge_forwards_stdio_json_rpc_to_the_remote_server()
    {
        var stdin = new StringReader(string.Join(Environment.NewLine,
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}"""));

        var (exit, output, error) = await RunAsync(json: true, stdin, "mcp");

        exit.ShouldBe(0, error);
        var replies = output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Select(l => JsonElement.Parse(l)).ToList();
        replies.Select(r => r.GetProperty("id").GetInt32()).Order().ShouldBe([1, 2]);
        var tools = replies.Single(r => r.GetProperty("id").GetInt32() == 2).GetProperty("result").GetProperty("tools");
        tools.EnumerateArray().Select(t => t.GetProperty("name").GetString()).ShouldContain("search_issues");
    }

    [Fact]
    public async Task Meeting_commands_start_listen_and_approve()
    {
        await RunJsonAsync("issue", "create", "--project", "cli", "--title", "Meeting item");
        await RunJsonAsync("meeting", "start", "--project", "cli", "--language", "da");

        var proposals = await RunJsonAsync("meeting", "say", "CLI-1", "er", "færdig");
        var id = proposals[0].GetProperty("id").GetString()!;
        proposals[0].GetProperty("issue").GetProperty("key").GetString().ShouldBe("CLI-1");

        var approved = await RunJsonAsync("meeting", "approve", id);
        approved[0].GetProperty("proposal").GetProperty("status").GetString().ShouldBe("applied");
        (await RunJsonAsync("issue", "get", "CLI-1")).GetProperty("state").GetString().ShouldBe("done");

        var (exit, _, error) = await RunAsync(false, "meeting", "undo");
        exit.ShouldBe(1);
        error.ShouldContain("--all");
    }

    [Theory]
    [InlineData("0.0.1", 1)]
    [InlineData("99.0.0", 0)]
    [InlineData(CliVersion.Unstamped, 0)]
    public async Task A_cli_older_than_the_server_warns_once_per_command(string version, int warnings)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var config = new CliConfig { InMemory = true, Url = "http://localhost", Token = _token, Workspace = _workspace };
        CliApp.Runtime.Value = new CliRuntime(config, stdout, stderr, Factory.Server.CreateHandler(), Json: true, Version: version);

        // Two API clients in one command: `status` is anonymous and `issue list` signs in, so run the busier one.
        var exit = await CliApp.BuildRoot().Parse(["issue", "list"]).InvokeAsync(
            new System.CommandLine.InvocationConfiguration { Error = stderr, Output = stdout }, Ct);

        exit.ShouldBe(0, stderr.ToString());
        stderr.ToString().Split("kupro update").Length.ShouldBe(warnings + 1);
    }

    [Theory]
    [InlineData("1.2.0", "1.10.0", true)]
    [InlineData("1.10.0", "1.2.0", false)]
    [InlineData("1.2.0", "1.2.0", false)]
    [InlineData("1.2.0-rc.1", "1.3.0", true)]
    [InlineData("1.2.0", null, false)]
    [InlineData("1.2.0", "soon", false)]
    public void Version_warning_compares_numerically(string current, string? minimum, bool warns) =>
        (CliVersion.Warning(current, minimum) is not null).ShouldBe(warns);

    private async Task<JsonElement> RunJsonAsync(params string[] args)
    {
        var (exit, output, error) = await RunAsync(json: true, args);
        exit.ShouldBe(0, error);
        return JsonElement.Parse(output);
    }

    private Task<(int Exit, string Out, string Error)> RunAsync(bool json, params string[] args) => RunAsync(json, null, args);

    [Theory]
    [InlineData("PROJ-1", "proj-1")]
    [InlineData("#4567", "#4567")]
    [InlineData("acme/web#89", "acme/web#89")]
    public async Task Issue_commands_take_an_old_key(string alias, string typed)
    {
        await RunJsonAsync("issue", "create", "--project", "cli", "--title", "Imported");
        await RunJsonAsync("issue", "create", "--project", "cli", "--title", "Other");
        var workspace = (await GetAsync<List<WorkspaceSummary>>(_owner, "/api/v1/workspaces")).Single(w => w.Slug == _workspace);
        await AddAliasesAsync(workspace.Id, (alias, "CLI-1"));

        (await RunJsonAsync("issue", "get", typed)).GetProperty("key").GetString().ShouldBe("CLI-1");
        (await RunJsonAsync("issue", "update", typed, "--state", "todo")).GetProperty("key").GetString().ShouldBe("CLI-1");
        (await RunJsonAsync("issue", "move", typed, "--after", "CLI-2")).GetProperty("key").GetString().ShouldBe("CLI-1");
        (await RunJsonAsync("issue", "comment", typed, "Found it")).GetProperty("body").GetString().ShouldBe("Found it");
        (await RunJsonAsync("issue", "close", typed)).GetProperty("state").GetString().ShouldBe("done");
    }

    [Fact]
    public async Task Agent_logs_time_closes_the_issue_and_reads_its_week_with_the_cli()
    {
        await RunJsonAsync("issue", "create", "--project", "cli", "--title", "Timed work");
        var (offExit, _, offError) = await RunAsync(json: true, "time", "log", "1h", "CLI-1");
        offExit.ShouldBe(1);
        offError.ShouldContain("time_registration_off");
        (await _owner.PatchAsJsonAsync($"/api/v1/workspaces/{_workspace}",
            new Kupro.Api.Features.Workspaces.UpdateWorkspaceRequest(TimeRegistration: true), Json.Options, Ct)).EnsureSuccessStatusCode();

        var entry = await RunJsonAsync("time", "log", "1h30m", "CLI-1", "--note", "Pairing", "--done");
        entry.GetProperty("minutes").GetInt32().ShouldBe(90);
        entry.GetProperty("locked").GetBoolean().ShouldBeTrue();
        (await RunJsonAsync("issue", "get", "CLI-1")).GetProperty("state").GetString().ShouldBe("done");

        var week = await RunJsonAsync("time", "week");
        week.GetProperty("totalMinutes").GetInt32().ShouldBe(90);
        var (exit, table, _) = await RunAsync(json: false, "time", "week");
        exit.ShouldBe(0);
        table.ShouldContain("CLI-1 (locked)");
        table.ShouldContain("= 1h30m");
    }

    [Theory]
    [InlineData("1h30m", 90)]
    [InlineData("90m", 90)]
    [InlineData("1.5h", 90)]
    [InlineData("1,5h", 90)]
    [InlineData("1:30", 90)]
    [InlineData("2h", 120)]
    [InlineData("15min", 15)]
    public void Durations_read_as_minutes(string text, int minutes) =>
        Kupro.Cli.Commands.TimeCommands.ParseDuration(text).ShouldBe(minutes);

    [Theory]
    [InlineData("90")]
    [InlineData("25h")]
    [InlineData("0m")]
    [InlineData("soon")]
    public void Durations_out_of_range_or_unreadable_are_refused(string text) =>
        Should.Throw<CliException>(() => Kupro.Cli.Commands.TimeCommands.ParseDuration(text));

    [Fact]
    public async Task Issue_delete_shows_what_goes_and_needs_yes_without_a_terminal()
    {
        await RunJsonAsync("issue", "create", "--project", "cli", "--title", "Epic", "--type", "epic");
        await RunJsonAsync("issue", "create", "--project", "cli", "--title", "Under it", "--parent", "CLI-1");

        var dry = await RunAsync(false, "issue", "delete", "CLI-1", "--dry-run");
        dry.Exit.ShouldBe(0, dry.Error);
        dry.Out.ShouldContain("Sub-issues");
        dry.Out.ShouldMatch(@"Reviews\W+0");
        var parent = await RunAsync(false, "issue", "delete", "CLI-1", "--yes");
        parent.Exit.ShouldNotBe(0);
        parent.Error.ShouldContain("--with-sub-issues");
        var unasked = await RunAsync(false, "issue", "delete", "CLI-2");
        unasked.Exit.ShouldNotBe(0);
        unasked.Error.ShouldContain("--yes");
        (await RunJsonAsync("issue", "get", "CLI-2")).GetProperty("key").GetString().ShouldBe("CLI-2");

        var shown = (await RunJsonAsync("issue", "delete", "CLI-1", "--dry-run")).GetProperty("version").GetString()!;
        await RunJsonAsync("issue", "create", "--project", "cli", "--title", "Added since", "--parent", "CLI-1");
        (await RunAsync(false, "issue", "delete", "CLI-1", "--with-sub-issues", "--yes", "--if-version", shown)).Exit.ShouldNotBe(0);

        var deleted = await RunAsync(false, "issue", "delete", "CLI-1", "--with-sub-issues", "--yes");

        (deleted.Exit, deleted.Out.Trim()).ShouldBe((0, "Deleted CLI-1."), deleted.Error);
        var gone = await RunAsync(false, "issue", "get", "CLI-2");
        gone.Exit.ShouldNotBe(0);
        gone.Error.ShouldContain("CLI-2 was deleted by");
    }

    [Fact]
    public async Task A_refused_issue_delete_names_the_issues_and_suggests_canceling()
    {
        await _owner.PatchAsJsonAsync($"/api/v1/workspaces/{_workspace}", new UpdateWorkspaceRequest(TimeRegistration: true), Json.Options, Ct);
        await RunJsonAsync("issue", "create", "--project", "cli", "--title", "Worked on");
        await _owner.PostAsJsonAsync($"/api/v1/workspaces/{_workspace}/time", new Api.Features.Time.LogTimeRequest("CLI-1", 30), Json.Options, Ct);

        var refused = await RunAsync(false, "issue", "delete", "CLI-1", "--yes");

        refused.Exit.ShouldNotBe(0);
        refused.Error.ShouldContain("time is or was logged on CLI-1");
        refused.Error.ShouldContain("kupro issue close CLI-1 --canceled");
    }

    /// <summary>The server answers a write and then can't be reached for the read after it.</summary>
    private sealed class FailTheRead(HttpMessageHandler server) : DelegatingHandler(server)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/issues/CLI-1", StringComparison.Ordinal)
                ? throw new HttpRequestException("The connection was lost.")
                : base.SendAsync(request, cancellationToken);
    }

    private Task<(int Exit, string Out, string Error)> RunAsync(bool json, TextReader? stdin, params string[] args) =>
        RunAsync(json, stdin, Factory.Server.CreateHandler(), args);

    private async Task<(int Exit, string Out, string Error)> RunAsync(bool json, TextReader? stdin, HttpMessageHandler server, params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var config = new CliConfig { InMemory = true, Url = "http://localhost", Token = _token, Workspace = _workspace };
        CliApp.Runtime.Value = new CliRuntime(config, stdout, stderr, server, json, stdin);
        var parse = CliApp.BuildRoot().Parse(args);
        var exit = await parse.InvokeAsync(new System.CommandLine.InvocationConfiguration { Error = stderr, Output = stdout }, Ct);
        return (exit, stdout.ToString(), stderr.ToString());
    }
}
