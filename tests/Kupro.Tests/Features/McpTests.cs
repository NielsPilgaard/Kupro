using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Tokens;
using Kupro.Api.Features.Workspaces;
using Kupro.Tests.Infrastructure;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Kupro.Tests.Features;

/// <summary>Remote MCP server over streamable HTTP, driven by the official MCP client (task 006).</summary>
public sealed class McpTests(PostgresFixture postgres) : ApiTestBase(postgres)
{
    private string _workspace = null!;
    private string _agentToken = null!;
    private HttpClient _owner = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        var (client, workspace, _) = await NewWorkspaceAsync();
        _owner = client;
        _workspace = workspace.Slug;
        await ReadAsync<ProjectResponse>(await client.PostAsJsonAsync($"/api/v1/workspaces/{_workspace}/projects",
            new CreateProjectRequest("MCP", "MCP project"), Json.Options, Ct), HttpStatusCode.Created);
        _agentToken = (await NewTokenAsync(client, new("claude", ApiTokenKind.Agent, "claude", null, _workspace))).Secret;
    }

    [Fact]
    public async Task Lists_the_coarse_tools()
    {
        await using var mcp = await ConnectAsync();

        var tools = (await mcp.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name).ToList();

        tools.ShouldContain("search_issues");
        tools.ShouldContain("create_issues");
        tools.ShouldContain("update_issues");
        tools.ShouldContain("get_context");
        tools.ShouldContain("relations");
        tools.ShouldContain("time");
        tools.ShouldNotContain("relate_issues");
    }

    [Fact]
    public async Task Tool_list_is_cacheable_for_an_hour_on_the_current_protocol()
    {
        await using var mcp = await ConnectAsync("2026-07-28");

        var first = await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct);
        var second = await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct);

        first.TimeToLive.ShouldBe(TimeSpan.FromHours(1));
        first.CacheScope.ShouldBe(CacheScope.Private, "the endpoint requires authentication");
        first.Tools.Select(t => t.Name).ShouldBe(second.Tools.Select(t => t.Name));
        first.Tools.Select(t => t.Name).ShouldBeInOrder(SortDirection.Ascending, StringComparer.Ordinal);
    }

    [Fact]
    public async Task Tool_list_sends_ttlMs_on_the_wire()
    {
        var http = Factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _agentToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "tools/list",
                @params = new Dictionary<string, object>
                {
                    ["_meta"] = new Dictionary<string, object>
                    {
                        ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
                        ["io.modelcontextprotocol/clientInfo"] = new { name = "test", version = "1" },
                        ["io.modelcontextprotocol/clientCapabilities"] = new { },
                    },
                },
            }),
        };
        request.Headers.Add("MCP-Protocol-Version", "2026-07-28");
        request.Headers.Add("Mcp-Method", "tools/list");
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");

        var response = await http.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        body.ShouldContain("\"ttlMs\":3600000");
        body.ShouldContain("\"cacheScope\":\"private\"");
    }

    [Fact]
    public async Task Tool_list_has_no_filler_and_works_on_the_older_protocol()
    {
        await using var mcp = await ConnectAsync("2025-11-25");

        var list = await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct);
        var json = JsonSerializer.Serialize(list, McpJsonUtilities.DefaultOptions);
        json.ShouldNotContain("\"default\":null");
        json.ShouldNotContain("\"null\"");
        (await CallAsync(mcp, "get_context", new())).GetProperty("projects").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task Responses_stay_within_their_byte_limits_on_the_reference_dataset()
    {
        // 1,000 dated epics across 3 projects, 300 tasks: what get_plan's full view measured 227 KB on, at a seedable size.
        await using var mcp = await ConnectAsync();
        foreach (var project in new[] { "REF", "OPS" })
        {
            await CallAsync(mcp, "create_project", new() { ["key"] = project, ["name"] = project });
        }

        string[] projects = ["MCP", "REF", "OPS"];
        for (var batch = 0; batch < 10; batch++)
        {
            await CallAsync(mcp, "create_issues", new()
            {
                ["issues"] = Enumerable.Range(0, 100).Select(i => new
                {
                    project = projects[i % 3],
                    title = $"Dependency issue {batch}-{i}",
                    type = "epic",
                    effort = 40,
                    startDate = "2027-01-01",
                    dueDate = "2027-06-30",
                }).ToArray(),
            });
        }

        var tasks = new List<string>();
        for (var batch = 0; batch < 3; batch++)
        {
            var created = await CallAsync(mcp, "create_issues", new()
            {
                ["issues"] = Enumerable.Range(0, 100).Select(i => new
                {
                    project = "MCP",
                    title = $"Dependency issue {batch}-{i}",
                    state = "todo",
                    effort = 2,
                    labels = new[] { "backend", "api" },
                }).ToArray(),
            });
            tasks.AddRange(created.EnumerateArray().Select(i => i.GetProperty("key").GetString()!));
        }

        (await TextAsync(mcp, "get_plan", new())).Length.ShouldBeLessThan(10_000, "ADR-001 IMP-003");
        (await TextAsync(mcp, "search_issues", new())).Length.ShouldBeLessThan(4_000, "ADR-001 IMP-003");
        (await TextAsync(mcp, "update_issues", new()
        {
            ["items"] = tasks.Take(100).Select(key => new { key, changes = new { state = "inProgress" } }).ToArray(),
        })).Length.ShouldBeLessThan(15_000, "ADR-001 IMP-003");
        (await TextAsync(mcp, "get_context", new())).Length.ShouldBeLessThan(6_000, "ADR-001 IMP-003");
        // The full view is still there for who asks, and is what the summary saves.
        (await TextAsync(mcp, "get_plan", new() { ["view"] = "full" })).Length.ShouldBeGreaterThan(100_000);
    }

    [Fact]
    public async Task Whats_on_my_plate_takes_two_calls()
    {
        var token = (await NewTokenAsync(_owner, new("me", ApiTokenKind.Personal))).Secret;
        await using var mcp = await ConnectAsync(token: token);
        await CallAsync(mcp, "create_issues", new()
        {
            ["issues"] = new object[]
            {
                new { project = "MCP", title = "Mine", state = "inProgress", assignee = "me", description = "The details" },
                new { project = "MCP", title = "Finished", state = "done", assignee = "me" },
                new { project = "MCP", title = "Someone else's", state = "todo" },
            },
        });

        var context = await CallAsync(mcp, "get_context", new());
        var keys = context.GetProperty("myIssues").EnumerateArray().Select(i => i.GetProperty("key").GetString()).ToArray();
        var issues = await CallAsync(mcp, "get_issue", new() { ["keys"] = keys });

        keys.ShouldBe(["MCP-1"]);
        issues.GetProperty("issues").EnumerateArray().ShouldHaveSingleItem().GetProperty("description").GetString().ShouldBe("The details");
    }

    [Fact]
    public async Task Context_includes_only_what_is_asked_and_caps_members_and_labels()
    {
        await using var mcp = await ConnectAsync();
        await CallAsync(mcp, "create_issues", new()
        {
            ["issues"] = new object[] { new { project = "MCP", title = "Many labels", labels = Enumerable.Range(0, 60).Select(i => $"label-{i}").ToArray() } },
        });

        var labels = await CallAsync(mcp, "get_context", new() { ["include"] = new[] { "labels" } });
        labels.GetProperty("labels").GetArrayLength().ShouldBe(50);
        labels.GetProperty("labelsTotal").GetInt32().ShouldBe(60);
        labels.GetProperty("me").GetProperty("agent").GetString().ShouldBe("claude");
        labels.GetProperty("workspaces").EnumerateArray().ShouldHaveSingleItem();
        labels.TryGetProperty("projects", out _).ShouldBeFalse();
        labels.TryGetProperty("members", out _).ShouldBeFalse();

        var all = await CallAsync(mcp, "get_context", new());
        all.GetProperty("members").EnumerateArray().Select(m => m.GetProperty("kind").GetString()).ShouldContain("human");
        all.TryGetProperty("membersTotal", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Context_lists_only_workspaces_when_you_are_in_several_and_name_none()
    {
        var slug = (await ReadAsync<WorkspaceSummary>(await _owner.PostAsJsonAsync("/api/v1/workspaces",
            new CreateWorkspaceRequest("Second", "w-" + Guid.NewGuid().ToString("N")[..12]), Json.Options, Ct), HttpStatusCode.Created)).Slug;
        var token = (await NewTokenAsync(_owner, new("me", ApiTokenKind.Personal))).Secret;
        await using var mcp = await ConnectAsync(token: token);

        var context = await CallAsync(mcp, "get_context", new());
        context.GetProperty("workspaces").GetArrayLength().ShouldBe(2);
        context.TryGetProperty("projects", out _).ShouldBeFalse();

        var named = await CallAsync(mcp, "get_context", new() { ["workspace"] = slug });
        named.GetProperty("workspace").GetProperty("slug").GetString().ShouldBe(slug);
    }

    [Fact]
    public async Task Search_rows_are_compact_and_fields_add_the_rest()
    {
        await using var mcp = await ConnectAsync();
        await CallAsync(mcp, "create_issues", new() { ["issues"] = new object[] { new { project = "MCP", title = "Row", dueDate = "2027-03-01" } } });

        var row = (await CallAsync(mcp, "search_issues", new())).GetProperty("items")[0];
        row.TryGetProperty("id", out _).ShouldBeFalse();
        row.TryGetProperty("rank", out _).ShouldBeFalse();
        row.TryGetProperty("updatedAt", out _).ShouldBeFalse();
        row.TryGetProperty("dueDate", out _).ShouldBeFalse();

        var asked = (await CallAsync(mcp, "search_issues", new() { ["fields"] = new[] { "dueDate", "id" } })).GetProperty("items")[0];
        asked.GetProperty("dueDate").GetString().ShouldBe("2027-03-01");
        asked.TryGetProperty("id", out _).ShouldBeTrue();
        asked.TryGetProperty("rank", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Get_issue_reads_many_keys_with_activity_and_reports_missing_ones_per_key()
    {
        await using var mcp = await ConnectAsync();
        await CallAsync(mcp, "create_issues", new()
        {
            ["issues"] = new object[] { new { project = "MCP", title = "First" }, new { project = "MCP", title = "Second" } },
        });
        await CallAsync(mcp, "comment", new() { ["action"] = "add", ["key"] = "MCP-2", ["body"] = "A remark" });

        var result = await CallAsync(mcp, "get_issue", new() { ["keys"] = new[] { "mcp-2", "MCP-404", "MCP-1" }, ["include"] = new[] { "activity" } });

        result.GetProperty("issues").EnumerateArray().Select(i => i.GetProperty("key").GetString()).ShouldBe(["MCP-2", "MCP-1"]);
        var error = result.GetProperty("errors").EnumerateArray().ShouldHaveSingleItem();
        error.GetProperty("key").GetString().ShouldBe("MCP-404");
        error.GetProperty("code").GetString().ShouldBe("issue_not_found");
        var activity = result.GetProperty("activity");
        activity.GetProperty("MCP-1").GetArrayLength().ShouldBe(1);
        activity.GetProperty("MCP-2").EnumerateArray().Select(i => i.GetProperty("kind").GetString()).ShouldBe(["created", "comment"]);

        var plain = await CallAsync(mcp, "get_issue", new() { ["keys"] = new[] { "MCP-1" } });
        plain.TryGetProperty("activity", out _).ShouldBeFalse();
        plain.TryGetProperty("errors", out _).ShouldBeFalse();
        (await mcp.CallToolAsync("get_issue", new Dictionary<string, object?> { ["keys"] = Enumerable.Range(1, 21).Select(i => $"MCP-{i}").ToArray() }, cancellationToken: Ct))
            .IsError.ShouldBe(true);
    }

    [Fact]
    public async Task Danish_letters_and_plus_signs_come_through_unescaped()
    {
        await using var mcp = await ConnectAsync();
        await CallAsync(mcp, "create_issues", new() { ["issues"] = new object[] { new { project = "MCP", title = "Rød grød med fløde på æbler" } } });

        var text = await TextAsync(mcp, "search_issues", new() { ["fields"] = new[] { "createdAt" } });

        text.ShouldContain("Rød grød med fløde på æbler");
        text.ShouldNotContain("\\u");
    }

    [Fact]
    public async Task Summary_plan_leaves_out_cards_and_names_projects_for_their_months()
    {
        await using var mcp = await ConnectAsync();
        await CallAsync(mcp, "create_issues", new()
        {
            ["issues"] = new object[]
            {
                new { project = "MCP", title = "Blocker", type = "feature", effort = 10, startDate = "2027-01-01", dueDate = "2027-03-31" },
                new { project = "MCP", title = "Blocked", type = "feature", effort = 10, startDate = "2027-02-01", dueDate = "2027-03-31" },
            },
        });
        await CallAsync(mcp, "relations", new() { ["action"] = "relate", ["key"] = "MCP-1", ["type"] = "blocks", ["target"] = "MCP-2" });
        var horizon = new Dictionary<string, object?> { ["from"] = "2027-01-01", ["to"] = "2027-03-01" };

        var summary = await CallAsync(mcp, "get_plan", horizon);
        summary.GetProperty("totals").GetArrayLength().ShouldBe(3);
        summary.GetProperty("violatedDependencies").GetInt32().ShouldBe(1);
        summary.GetProperty("dependencies").GetArrayLength().ShouldBe(0);
        var project = summary.GetProperty("projects")[0];
        project.GetProperty("cards").GetArrayLength().ShouldBe(0);
        project.GetProperty("months").GetArrayLength().ShouldBe(0);

        var named = await CallAsync(mcp, "get_plan", new(horizon) { ["project"] = new[] { "MCP" } });
        named.GetProperty("projects")[0].GetProperty("months").GetArrayLength().ShouldBe(3);

        var full = await CallAsync(mcp, "get_plan", new(horizon) { ["view"] = "full" });
        full.GetProperty("projects")[0].GetProperty("cards").GetArrayLength().ShouldBe(2);
        full.GetProperty("dependencies").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task Agent_manages_issues_through_mcp()
    {
        await using var mcp = await ConnectAsync();

        var created = await CallAsync(mcp, "create_issues", new()
        {
            ["issues"] = new object[]
            {
                new { project = "MCP", title = "Epic from agent", type = "epic" },
                new { project = "MCP", title = "Task from agent", parent = "#0", labels = new[] { "bug" } },
            },
        });
        created.EnumerateArray().Select(i => i.GetProperty("key").GetString()).ShouldBe(["MCP-1", "MCP-2"]);

        var updated = await CallAsync(mcp, "update_issues", new()
        {
            ["items"] = new object[] { new { key = "MCP-2", changes = new { state = "done" } } },
        });
        updated[0].GetProperty("state").GetString().ShouldBe("done");

        var page = await CallAsync(mcp, "search_issues", new() { ["label"] = "bug" });
        var only = page.GetProperty("items").EnumerateArray().ShouldHaveSingleItem();
        (!only.TryGetProperty("assignee", out var assignee) || assignee.ValueKind == System.Text.Json.JsonValueKind.Null).ShouldBeTrue();
    }

    [Fact]
    public async Task Agent_edits_part_of_a_description_and_reads_what_someone_else_changed()
    {
        await using var mcp = await ConnectAsync();
        await ReadAsync<IssueDetail>(await _owner.PostAsJsonAsync($"/api/v1/workspaces/{_workspace}/issues",
            new CreateIssueRequest("MCP", "Spec", Description: "one\ntwo\nthree"), Json.Options, Ct), HttpStatusCode.Created);
        object Edit(string old, string @new, int version) =>
            new object[] { new { key = "MCP-1", changes = new { descriptionEdits = new[] { new { old, @new } }, ifVersion = version } } };

        (await CallAsync(mcp, "update_issues", new() { ["items"] = Edit("two", "2", 1) }))[0].GetProperty("version").GetInt32().ShouldBe(2);

        var refused = await mcp.CallToolAsync("update_issues", new Dictionary<string, object?> { ["items"] = Edit("three", "3", 1) }, cancellationToken: Ct);
        refused.IsError.ShouldBe(true);
        var text = refused.Content.OfType<TextContentBlock>().Single().Text;
        text.ShouldContain("description_changed: ");
        text.ShouldContain("-two\n+2\n");

        // The API's annotations aren't checked here, so the rules say it themselves.
        object[] malformed = [new { old = "" }, new { old = "", @new = "x" }, new { old = "three" }, new { @new = "x" }];
        foreach (var edit in malformed)
        {
            var bad = await mcp.CallToolAsync("update_issues", new Dictionary<string, object?>
            {
                ["items"] = new object[] { new { key = "MCP-1", changes = new { descriptionEdits = new[] { edit } } } },
            }, cancellationToken: Ct);
            bad.IsError.ShouldBe(true);
            bad.Content.OfType<TextContentBlock>().Single().Text.ShouldContain("invalid_description_change: descriptionEdits[0]");
        }

        (await CallAsync(mcp, "get_issue_version", new() { ["key"] = "MCP-1", ["version"] = 1 })).GetProperty("description").GetString().ShouldBe("one\ntwo\nthree");
        var diff = await CallAsync(mcp, "get_issue_version", new() { ["key"] = "MCP-1", ["diffFrom"] = 1 });
        (diff.GetProperty("from").GetInt32(), diff.GetProperty("to").GetInt32()).ShouldBe((1, 2));
        diff.GetProperty("diff").GetString()!.ShouldContain("-two\n+2\n");
        (await CallAsync(mcp, "get_issue", new() { ["keys"] = new[] { "MCP-1" } })).GetProperty("issues")[0].GetProperty("version").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task Agent_proposes_a_decision_and_its_owner_decides_through_mcp()
    {
        await using var agent = await ConnectAsync();
        await using var person = await ConnectAsync(token: (await NewTokenAsync(_owner, new("mine", ApiTokenKind.Personal, null, null, _workspace))).Secret);
        await CallAsync(agent, "create_issues", new() { ["issues"] = new object[] { new { project = "MCP", title = "Spec" } } });
        object Option(string title) => new { title, gives = "Something", costs = "Something else" };

        var proposed = await CallAsync(agent, "decisions", new()
        {
            ["action"] = "propose",
            ["key"] = "MCP-1",
            ["items"] = new object[] { new { question = "Where?", whyItMatters = "Hard to move.", options = new[] { Option("Postgres"), Option("Redis") }, proposal = new { option = "A", reason = "Simple" } } },
        });
        (proposed[0].GetProperty("number").GetString(), proposed[0].GetProperty("state").GetString()).ShouldBe(("D1", "open"));

        // The API's annotations aren't checked here, so the rules say it themselves.
        await RefusedAsync(agent, new() { ["action"] = "propose", ["key"] = "MCP-1", ["items"] = new object[] { new { question = "Where?" } } }, "invalid_decision: ");
        await RefusedAsync(agent, new() { ["action"] = "decide", ["key"] = "MCP-1" }, "invalid_arguments: ");

        (await CallAsync(agent, "search_issues", new() { ["query"] = "decision:open" })).GetProperty("items")[0].GetProperty("key").GetString().ShouldBe("MCP-1");
        var started = await CallAsync(agent, "update_issues", new() { ["items"] = new object[] { new { key = "MCP-1", changes = new { state = "inProgress" } } } });
        started[0].GetProperty("openDecisions").GetInt32().ShouldBe(1);

        Dictionary<string, object?> decide = new() { ["action"] = "decide", ["key"] = "MCP-1", ["decision"] = "D1", ["option"] = "B", ["reason"] = "Fast", ["ifVersion"] = 1 };
        await RefusedAsync(agent, decide, "decision_not_human: ");
        await RefusedAsync(person, new() { ["action"] = "update", ["key"] = "MCP-1", ["decision"] = "D1", ["changes"] = new { question = "Which?" }, ["ifVersion"] = 7 }, "decision_changed: ");
        (await CallAsync(person, "decisions", decide)).GetProperty("outcome").GetString().ShouldBe("Redis");

        var issue = (await CallAsync(agent, "get_issue", new() { ["keys"] = new[] { "MCP-1" } })).GetProperty("issues")[0].GetProperty("decisions")[0];
        (issue.GetProperty("outcome").GetString(), issue.GetProperty("reason").GetString()).ShouldBe(("Redis", "Fast"));
        issue.TryGetProperty("options", out _).ShouldBeFalse();
        var full = (await CallAsync(agent, "get_issue", new() { ["keys"] = new[] { "MCP-1" }, ["include"] = new[] { "decisions" } })).GetProperty("decisions").GetProperty("MCP-1")[0];
        full.GetProperty("options").GetArrayLength().ShouldBe(2);
        full.GetProperty("outcome").GetProperty("via").GetString().ShouldBe("mcp");

        async Task RefusedAsync(McpClient mcp, Dictionary<string, object?> args, string message)
        {
            var refused = await mcp.CallToolAsync("decisions", args, cancellationToken: Ct);
            refused.IsError.ShouldBe(true);
            refused.Content.OfType<TextContentBlock>().Single().Text.ShouldContain(message);
        }
    }

    [Fact]
    public async Task Agent_reviews_a_spec_through_mcp_and_the_findings_get_resolved()
    {
        await using var agent = await ConnectAsync();
        await CallAsync(agent, "create_issues", new() { ["issues"] = new object[] { new { project = "MCP", title = "Spec", description = "It is fast" } } });

        (await TextAsync(agent, "get_review", new() { ["key"] = "MCP-1" })).ShouldStartWith("# Review of MCP-1: Spec\n");
        Dictionary<string, object?> Review(object finding) => new() { ["key"] = "MCP-1", ["version"] = 1, ["summary"] = "Read it all.", ["findings"] = new[] { finding } };
        await RefusedAsync("submit_review", Review(new { body = "Made up.", quote = "is slow" }), "quote_not_found: findings[0]");
        // The API's annotations aren't checked here, so the rules say it themselves.
        await RefusedAsync("submit_review", Review(new { body = new string('x', 20_001) }), "invalid_review: findings[0].body");
        await RefusedAsync("submit_review", Review(new { body = "Which?", @decision = "nonsense" }), "invalid_review: findings[0].decision");
        await RefusedAsync("submit_review", Review(new { body = "Where?", code = new[] { new { repo = "https://github.com/acme/app", commit = "abc", path = "a.cs" } } }), "invalid_review: findings[0].code[0]");

        var review = await CallAsync(agent, "submit_review", Review(new { body = "How fast?", quote = "is fast", blocking = true }));
        (review.GetProperty("version").GetInt32(), review.GetProperty("findings").GetArrayLength()).ShouldBe((1, 1));
        var id = review.GetProperty("findings")[0].GetString();
        (await TextAsync(agent, "get_review", new() { ["key"] = "MCP-1", ["since"] = 1 })).ShouldContain($"- Id: {id}");

        var started = await CallAsync(agent, "update_issues", new() { ["items"] = new object[] { new { key = "MCP-1", changes = new { state = "inProgress" } } } });
        started[0].GetProperty("blockingFindings").GetInt32().ShouldBe(1);
        started[0].TryGetProperty("openDecisions", out _).ShouldBeFalse();

        (await CallAsync(agent, "comment", new() { ["action"] = "resolve", ["id"] = id, ["body"] = "Under 100 ms" }))
            .GetProperty("finding").GetProperty("resolved").GetProperty("reply").GetString().ShouldBe("Under 100 ms");
        (await CallAsync(agent, "get_issue", new() { ["keys"] = new[] { "MCP-1" } })).GetProperty("issues")[0].GetProperty("review").GetProperty("blocking").GetInt32().ShouldBe(0);
        await RefusedAsync("comment", new() { ["action"] = "resolve", ["id"] = id }, "finding_resolved: ");
        (await CallAsync(agent, "comment", new() { ["action"] = "reopen", ["id"] = id })).GetProperty("finding").TryGetProperty("resolved", out _).ShouldBeFalse();

        async Task RefusedAsync(string tool, Dictionary<string, object?> args, string message)
        {
            var refused = await agent.CallToolAsync(tool, args, cancellationToken: Ct);
            refused.IsError.ShouldBe(true);
            refused.Content.OfType<TextContentBlock>().Single().Text.ShouldContain(message);
        }
    }

    /// <summary>A builder reads the spec with what was decided; the options cost nothing until asked for (ADR-001 IMP-003).</summary>
    [Fact]
    public async Task Ten_decisions_add_little_to_a_large_spec()
    {
        await using var mcp = await ConnectAsync();
        var spec = new string('x', 31_000);
        await ReadAsync<IssueDetail>(await _owner.PostAsJsonAsync($"/api/v1/workspaces/{_workspace}/issues", new CreateIssueRequest("MCP", "Spec", Description: spec), Json.Options, Ct), HttpStatusCode.Created);
        object Option() => new { title = "An option", gives = new string('g', 300), costs = new string('c', 300) };
        await CallAsync(mcp, "decisions", new()
        {
            ["action"] = "propose",
            ["key"] = "MCP-1",
            ["items"] = Enumerable.Range(0, 10).Select(n => new { question = $"What about question number {n}?", whyItMatters = "Hard to move.", options = new[] { Option(), Option(), Option() }, proposal = new { option = "A", reason = "Simple" } }).ToArray(),
        });

        (await TextAsync(mcp, "get_issue", new() { ["keys"] = new[] { "MCP-1" } })).Length.ShouldBeInRange(spec.Length, spec.Length + 3_000);
        (await TextAsync(mcp, "get_issue", new() { ["keys"] = new[] { "MCP-1" }, ["include"] = new[] { "decisions" } })).Length.ShouldBeLessThan(spec.Length + 30_000);
        (await TextAsync(mcp, "get_review", new() { ["key"] = "MCP-1" })).Length.ShouldBeInRange(spec.Length + 18_000, spec.Length + 25_000);
    }

    [Fact]
    public async Task Agent_runs_a_sprint_through_mcp()
    {
        await using var mcp = await ConnectAsync();

        var sprint = await CallAsync(mcp, "manage_sprint", new()
        {
            ["action"] = "create",
            ["project"] = "MCP",
            ["name"] = "Agent sprint",
            ["startDate"] = "2027-02-01",
            ["endDate"] = "2027-02-12",
        });
        var id = sprint.GetProperty("id").GetString();
        await CallAsync(mcp, "manage_sprint", new() { ["action"] = "start", ["id"] = id });
        await CallAsync(mcp, "create_issues", new()
        {
            ["issues"] = new object[]
            {
                new { project = "MCP", title = "In sprint", sprint = "active", effort = 4 },
                new { project = "MCP", title = "Dropped", sprint = "active", effort = 10, state = "canceled" },
            },
        });

        var active = (await CallAsync(mcp, "list_sprints", new() { ["project"] = "MCP", ["state"] = new[] { "active" } })).EnumerateArray().ShouldHaveSingleItem();
        active.GetProperty("issueCount").GetInt32().ShouldBe(2);
        active.GetProperty("effort").GetDecimal().ShouldBe(4m, "canceled work counts nowhere");

        var closed = await CallAsync(mcp, "manage_sprint", new() { ["action"] = "close", ["id"] = id, ["moveUnfinishedTo"] = "backlog" });
        closed.GetProperty("moved").GetInt32().ShouldBe(1);

        var oops = (await CallAsync(mcp, "manage_sprint", new()
        {
            ["action"] = "create",
            ["project"] = "MCP",
            ["name"] = "Oops",
            ["startDate"] = "2027-03-01",
            ["endDate"] = "2027-03-12",
        })).GetProperty("id").GetString();
        (await TextAsync(mcp, "manage_sprint", new() { ["action"] = "delete", ["id"] = oops })).ShouldContain("deleted");
        (await CallAsync(mcp, "list_sprints", new() { ["project"] = "MCP" })).EnumerateArray().ShouldHaveSingleItem().GetProperty("name").GetString().ShouldBe("Agent sprint");
    }

    [Fact]
    public async Task Agent_splits_what_is_in_review_at_half_its_effort_through_mcp()
    {
        await using var mcp = await ConnectAsync();
        var id = (await CallAsync(mcp, "manage_sprint", new()
        {
            ["action"] = "create",
            ["project"] = "MCP",
            ["name"] = "Fourteen",
            ["startDate"] = "2027-01-04",
            ["endDate"] = "2027-01-15",
        })).GetProperty("id").GetString();
        await CallAsync(mcp, "manage_sprint", new()
        {
            ["action"] = "create",
            ["project"] = "MCP",
            ["name"] = "Fifteen",
            ["startDate"] = "2027-01-18",
            ["endDate"] = "2027-01-29",
        });
        await CallAsync(mcp, "manage_sprint", new() { ["action"] = "start", ["id"] = id });
        await CallAsync(mcp, "create_issues", new()
        {
            ["issues"] = new object[]
            {
                new { project = "MCP", title = "In review", state = "inReview", effort = 8, sprint = "active" },
                new { project = "MCP", title = "Not started", state = "todo", effort = 2, sprint = "active" },
            },
        });

        var review = await CallAsync(mcp, "get_sprint_review", new() { ["id"] = id });
        var items = review.GetProperty("unfinished").EnumerateArray()
            .Where(i => i.GetProperty("state").GetString() == "inReview")
            .Select(i => new { issue = i.GetProperty("key").GetString(), outcome = "split", hoursLeft = i.GetProperty("effort").GetDecimal() / 2 })
            .ToArray();
        var closed = await CallAsync(mcp, "manage_sprint", new() { ["action"] = "close", ["id"] = id, ["items"] = items, ["startNext"] = true });

        closed.GetProperty("splits")[0].GetProperty("hoursDone").GetDecimal().ShouldBe(4);
        closed.GetProperty("started").GetProperty("name").GetString().ShouldBe("Fifteen");
        var burndown = await CallAsync(mcp, "get_sprint_burndown", new() { ["id"] = id, ["by"] = "assignee" });
        burndown.GetProperty("assignees").EnumerateArray().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Agent_sets_and_removes_a_budget()
    {
        await using var mcp = await ConnectAsync();
        var saved = await CallAsync(mcp, "set_capacity", new()
        {
            ["project"] = "MCP",
            ["budget"] = new { hours = 11000, from = "2027-01-01", to = "2031-12-31" },
        });
        saved.GetProperty("budget").GetProperty("hours").GetDecimal().ShouldBe(11_000m);
        (await CallAsync(mcp, "get_plan", new())).GetProperty("projects")[0].GetProperty("budget").GetProperty("to").GetString().ShouldBe("2031-12-31");

        // One refused half leaves the other unsaved, whichever it is.
        var twice = new object[] { new { fromMonth = "2027-01-01", people = 1 }, new { fromMonth = "2027-01-15", people = 2 } };
        await mcp.CallToolAsync("set_capacity", new Dictionary<string, object?> { ["project"] = "MCP", ["entries"] = twice, ["budget"] = new { hours = 5 } }, cancellationToken: Ct);
        await mcp.CallToolAsync("set_capacity", new Dictionary<string, object?> { ["project"] = "MCP", ["entries"] = twice[..1], ["budget"] = new { hours = -5 } }, cancellationToken: Ct);
        var unchanged = (await CallAsync(mcp, "get_plan", new())).GetProperty("projects")[0];
        unchanged.GetProperty("budget").GetProperty("hours").GetDecimal().ShouldBe(11_000m);
        unchanged.GetProperty("capacity").GetArrayLength().ShouldBe(0);

        await CallAsync(mcp, "set_capacity", new() { ["project"] = "MCP", ["budget"] = new { hours = 0 } });

        (await TextAsync(mcp, "get_plan", new())).ShouldNotContain("plannedHours");
    }

    [Fact]
    public async Task Agent_answers_do_we_need_to_hire_with_get_plan()
    {
        await using var mcp = await ConnectAsync();
        await CallAsync(mcp, "set_capacity", new()
        {
            ["project"] = "MCP",
            ["entries"] = new object[] { new { fromMonth = "2027-04-01", people = 1 } },
        });
        await CallAsync(mcp, "create_issues", new()
        {
            ["issues"] = new object[] { new { project = "MCP", title = "Q2 push", type = "feature", effort = 600, startDate = "2027-04-01", dueDate = "2027-06-30" } },
        });

        var plan = await CallAsync(mcp, "get_plan", new() { ["from"] = "2027-04-01", ["to"] = "2027-06-01", ["project"] = new[] { "MCP" } });

        var april = plan.GetProperty("totals")[0];
        april.GetProperty("gapPeople").GetDecimal().ShouldBeGreaterThan(0m); // 600 h over Q2 is more than one person
        april.GetProperty("supplyPeople").GetDecimal().ShouldBe(1m);
    }

    [Fact]
    public async Task Agent_answers_do_we_make_the_workshop_with_get_plan_alone()
    {
        await using var mcp = await ConnectAsync();
        await CallAsync(mcp, "manage_milestone", new() { ["action"] = "create", ["name"] = "Workshop", ["date"] = "2027-01-31" });
        await CallAsync(mcp, "create_issues", new()
        {
            ["issues"] = new object[]
            {
                new { project = "MCP", title = "Feature", type = "feature" },
                new { project = "MCP", title = "Slides", parent = "#0", effort = 8, dueDate = "2027-01-20" },
                new { project = "MCP", title = "Later", parent = "#0", effort = 8, dueDate = "2027-02-20" },
                new { project = "MCP", title = "Some day", parent = "#0" },
            },
        });

        var plan = await CallAsync(mcp, "get_plan", new() { ["from"] = "2027-01-01", ["to"] = "2027-03-01" });

        var due = plan.GetProperty("milestones")[0].GetProperty("openDue");
        due.GetProperty("count").GetInt32().ShouldBe(1);
        due.GetProperty("hours").GetDecimal().ShouldBe(8m);
        var health = plan.GetProperty("projects")[0].GetProperty("health");
        health.GetProperty("featuresOpenByMilestone").GetInt32().ShouldBe(1);
        health.GetProperty("featuresPartlyDated").GetInt32().ShouldBe(1);

        var found = await CallAsync(mcp, "search_issues", new() { ["query"] = "due:<=milestone:\"Workshop\"" });
        found.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()).ShouldBe(["Slides"]);
    }

    [Fact]
    public async Task Service_errors_come_back_as_tool_errors_with_the_stable_code()
    {
        await using var mcp = await ConnectAsync();

        var result = await mcp.CallToolAsync("comment", new Dictionary<string, object?> { ["action"] = "add", ["key"] = "MCP-404", ["body"] = "Hello" }, cancellationToken: Ct);

        result.IsError.ShouldBe(true);
        result.Content.OfType<TextContentBlock>().Single().Text.ShouldContain("issue_not_found");
    }

    [Fact]
    public async Task Unauthenticated_clients_are_pointed_at_protected_resource_metadata()
    {
        using var client = Factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "ping" }) };

        var response = await client.SendAsync(request, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        response.Headers.WwwAuthenticate.ToString().ShouldContain("resource_metadata=");

        var metadata = JsonElement.Parse(await client.GetStringAsync("/.well-known/oauth-protected-resource", Ct));
        metadata.GetProperty("resource").GetString().ShouldEndWith("/mcp");
    }

    [Fact]
    public async Task Agents_discover_the_server_without_signing_in()
    {
        using var client = Factory.CreateClient();
        await using var mcp = await ConnectAsync();
        var tools = (await mcp.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name).Order(StringComparer.Ordinal).ToList();

        var card = JsonElement.Parse(await client.GetStringAsync("/.well-known/mcp.json", Ct));
        card.GetProperty("endpoint").GetString().ShouldEndWith("/mcp");
        card.GetProperty("authentication").GetProperty("protectedResourceMetadata").GetString().ShouldEndWith("/.well-known/oauth-protected-resource");
        card.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ShouldBe(tools);

        var llms = await client.GetAsync("/llms.txt", Ct);
        llms.Content.Headers.ContentType!.MediaType.ShouldBe("text/markdown");
        var text = await llms.Content.ReadAsStringAsync(Ct);
        text.ShouldStartWith("# Kupro");
        text.ShouldContain($"- `{tools[0]}`: ");
    }

    [Fact]
    public async Task Agent_runs_a_meeting_and_reviews_its_proposals_through_mcp()
    {
        await using var mcp = await ConnectAsync();
        await CallAsync(mcp, "create_issues", new() { ["issues"] = new[] { new { project = "MCP", title = "Standup item" } } });

        await CallAsync(mcp, "meeting", new() { ["action"] = "start", ["project"] = "MCP" });
        var said = await CallAsync(mcp, "meeting", new() { ["action"] = "say", ["text"] = "MCP-1 is done." });
        var id = said.GetProperty("proposals")[0].GetProperty("id").GetGuid();

        var reviewed = await CallAsync(mcp, "review_proposals", new() { ["items"] = new[] { new { id, decision = "approve" } } });
        reviewed[0].GetProperty("proposal").GetProperty("status").GetString().ShouldBe("applied");

        var undone = await CallAsync(mcp, "review_proposals", new() { ["items"] = new[] { new { id, decision = "undo" } } });
        undone[0].GetProperty("proposal").GetProperty("status").GetString().ShouldBe("undone");
        (await CallAsync(mcp, "get_issue", new() { ["keys"] = new[] { "MCP-1" } })).GetProperty("issues")[0].GetProperty("state").GetString().ShouldBe("backlog");
    }

    [Fact]
    public async Task Agent_relates_and_unrelates_issues_with_one_tool()
    {
        await using var mcp = await ConnectAsync();
        await CallAsync(mcp, "create_issues", new() { ["issues"] = new[] { new { project = "MCP", title = "One" }, new { project = "MCP", title = "Two" } } });

        var relation = await CallAsync(mcp, "relations", new() { ["action"] = "relate", ["key"] = "MCP-1", ["type"] = "relates", ["target"] = "MCP-2" });
        var removed = await TextAsync(mcp, "relations", new() { ["action"] = "unrelate", ["key"] = "MCP-1", ["relationId"] = relation.GetProperty("id").GetGuid() });

        removed.ShouldBe("removed");
        (await CallAsync(mcp, "get_issue", new() { ["keys"] = new[] { "MCP-1" } })).GetProperty("issues")[0].GetProperty("relations").GetArrayLength().ShouldBe(0);
        (await mcp.CallToolAsync("relations", new Dictionary<string, object?> { ["action"] = "relate", ["key"] = "MCP-1" }, cancellationToken: Ct))
            .IsError.ShouldBe(true);
    }

    [Fact]
    public async Task Agent_logs_time_for_its_person_and_closes_the_issue_in_the_same_call()
    {
        await using var mcp = await ConnectAsync();
        await CallAsync(mcp, "create_issues", new() { ["issues"] = new[] { new { project = "MCP", title = "Timed" } } });
        var off = await mcp.CallToolAsync("time", new Dictionary<string, object?> { ["action"] = "log", ["key"] = "MCP-1", ["minutes"] = 30 }, cancellationToken: Ct);
        off.IsError.ShouldBe(true);
        off.Content.OfType<TextContentBlock>().Single().Text.ShouldContain("time_registration_off");
        var before = await CallAsync(mcp, "get_issue", new() { ["keys"] = new[] { "MCP-1" } });
        (before.TryGetProperty("time", out var none) && none.ValueKind != JsonValueKind.Null).ShouldBeFalse();

        (await _owner.PatchAsJsonAsync($"/api/v1/workspaces/{_workspace}", new UpdateWorkspaceRequest(TimeRegistration: true), Json.Options, Ct))
            .EnsureSuccessStatusCode();
        var entry = await CallAsync(mcp, "time", new() { ["action"] = "log", ["key"] = "MCP-1", ["minutes"] = 90, ["note"] = "Pairing", ["state"] = "done" });

        entry.GetProperty("locked").GetBoolean().ShouldBeTrue();
        entry.GetProperty("member").GetProperty("kind").GetString().ShouldBe("human");
        var week = await CallAsync(mcp, "time", new() { ["action"] = "week" });
        week.GetProperty("days").GetArrayLength().ShouldBe(7);
        week.GetProperty("totalMinutes").GetInt32().ShouldBe(90);
        var issue = await CallAsync(mcp, "get_issue", new() { ["keys"] = new[] { "MCP-1" } });
        issue.GetProperty("issues")[0].GetProperty("state").GetString().ShouldBe("done");
        issue.GetProperty("time")[0].GetProperty("myMinutes").GetInt32().ShouldBe(90);
        (await mcp.CallToolAsync("time", new Dictionary<string, object?> { ["action"] = "delete", ["id"] = entry.GetProperty("id").GetGuid() }, cancellationToken: Ct))
            .Content.OfType<TextContentBlock>().Single().Text.ShouldContain("time_locked");
    }

    [Fact]
    public async Task Agent_cannot_reach_another_workspace()
    {
        var (_, theirs, _) = await NewWorkspaceAsync("Theirs");
        await using var mcp = await ConnectAsync();

        var result = await mcp.CallToolAsync("search_issues", new Dictionary<string, object?> { ["workspace"] = theirs.Slug }, cancellationToken: Ct);

        result.IsError.ShouldBe(true);
        result.Content.OfType<TextContentBlock>().Single().Text.ShouldContain("workspace_not_found");
    }

    [Fact]
    public async Task Only_operators_see_and_use_the_operator_tool()
    {
        await using var agent = await ConnectAsync();
        (await agent.ListToolsAsync(cancellationToken: Ct)).ShouldNotContain(t => t.Name == "operator");

        await using var person = await ConnectAsync(token: KuproApiFactory.CreateJwt(TestUser.New(), "mcp"));
        var refused = await person.CallToolAsync("operator", new Dictionary<string, object?> { ["action"] = "workspaces" }, cancellationToken: Ct);
        refused.IsError.ShouldBe(true);
        refused.Content.OfType<TextContentBlock>().Single().Text.ShouldContain("operator_only");

        await using var staff = await ConnectAsync(token: KuproApiFactory.CreateJwt(TestUser.New(), "mcp", ["kupro-operator"]));
        (await staff.ListToolsAsync(cancellationToken: Ct)).ShouldContain(t => t.Name == "operator");
        (await CallAsync(staff, "operator", new() { ["action"] = "waitlist", ["limit"] = 1 })).TryGetProperty("counts", out _).ShouldBeTrue();
        var workspaces = await CallAsync(staff, "operator", new() { ["action"] = "workspaces", ["search"] = _workspace });
        workspaces.GetProperty("items")[0].GetProperty("slug").GetString().ShouldBe(_workspace);
    }

    [Fact]
    public async Task Delete_issue_reports_first_and_deletes_only_what_the_agent_created()
    {
        await using var mcp = await ConnectAsync();
        await ReadAsync<IssueDetail>(await _owner.PostAsJsonAsync($"/api/v1/workspaces/{_workspace}/issues",
            new CreateIssueRequest("MCP", "A person's"), Json.Options, Ct), HttpStatusCode.Created);
        await CallAsync(mcp, "create_issues", new()
        {
            ["issues"] = new object[] { new { project = "MCP", title = "Test epic", type = "epic" }, new { project = "MCP", title = "Test task", parent = "#0" } },
        });

        var check = await CallAsync(mcp, "delete_issue", new() { ["key"] = "MCP-2", ["dryRun"] = true });
        check.GetProperty("subIssues").GetInt32().ShouldBe(1);
        (await RefusedAsync(mcp, new() { ["key"] = "MCP-2" })).ShouldContain("withSubIssues");
        (await RefusedAsync(mcp, new() { ["key"] = "MCP-1" })).ShouldContain("not_issue_creator");
        (await GetAsync<IssuePage>(_owner, $"/api/v1/workspaces/{_workspace}/issues")).Items.Count.ShouldBe(3, "nothing is deleted yet");

        await TextAsync(mcp, "delete_issue", new() { ["key"] = "MCP-2", ["withSubIssues"] = true });

        (await GetAsync<IssuePage>(_owner, $"/api/v1/workspaces/{_workspace}/issues")).Items.ShouldHaveSingleItem().Key.ShouldBe("MCP-1");
        (await TextAsync(mcp, "get_issue", new() { ["keys"] = new[] { "MCP-2" } })).ShouldContain("MCP-2 was deleted by");
    }

    private static async Task<string> RefusedAsync(McpClient mcp, Dictionary<string, object?> args)
    {
        var result = await mcp.CallToolAsync("delete_issue", args, cancellationToken: Ct);
        result.IsError.ShouldBe(true);
        return result.Content.OfType<TextContentBlock>().Single().Text;
    }

    [Fact]
    public async Task Every_issue_tool_takes_an_old_key()
    {
        var workspace = await GetAsync<List<WorkspaceSummary>>(_owner, "/api/v1/workspaces");
        await using var mcp = await ConnectAsync();
        await CallAsync(mcp, "create_issues", new()
        {
            ["issues"] = new[] { new { project = "MCP", title = "Epic", type = "epic" }, new { project = "MCP", title = "One", type = "task" }, new { project = "MCP", title = "Two", type = "task" } },
        });
        await AddAliasesAsync(workspace.Single(w => w.Slug == _workspace).Id, ("PROJ-1", "MCP-1"), ("#4567", "MCP-2"), ("PROJ-3", "MCP-3"));

        (await CallAsync(mcp, "update_issues", new() { ["items"] = new[] { new { key = "#4567", changes = new { state = "todo", parent = "proj-1" } } } }))
            [0].GetProperty("key").GetString().ShouldBe("MCP-2");
        await CallAsync(mcp, "comment", new() { ["action"] = "add", ["key"] = "#4567", ["body"] = "Found it" });
        (await CallAsync(mcp, "relations", new() { ["action"] = "relate", ["key"] = "#4567", ["type"] = "blocks", ["target"] = "PROJ-3" }))
            .GetProperty("issue").GetProperty("key").GetString().ShouldBe("MCP-3");
        (await CallAsync(mcp, "create_issues", new() { ["issues"] = new[] { new { project = "MCP", title = "Child", parent = "PROJ-1" } } }))
            [0].GetProperty("key").GetString().ShouldBe("MCP-4");
        (await CallAsync(mcp, "search_issues", new() { ["parent"] = "proj-1" })).GetProperty("items").GetArrayLength().ShouldBe(2);
        (await TextAsync(mcp, "delete_issue", new() { ["key"] = "PROJ-3" })).ShouldContain("deleted");
        (await GetAsync<IssueDetail>(_owner, $"/api/v1/workspaces/{_workspace}/issues/MCP-2")).Parent!.Key.ShouldBe("MCP-1");
    }

    private async Task<McpClient> ConnectAsync(string? protocolVersion = null, string? token = null)
    {
        var http = Factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token ?? _agentToken);
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
        }, http, ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, new McpClientOptions { ProtocolVersion = protocolVersion }, cancellationToken: Ct);
    }

    private static async Task<JsonElement> CallAsync(McpClient mcp, string tool, Dictionary<string, object?> args) =>
        JsonElement.Parse(await TextAsync(mcp, tool, args));

    private static async Task<string> TextAsync(McpClient mcp, string tool, Dictionary<string, object?> args)
    {
        var result = await mcp.CallToolAsync(tool, args, cancellationToken: Ct);
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        result.IsError.ShouldNotBe(true, text);
        return text;
    }
}
