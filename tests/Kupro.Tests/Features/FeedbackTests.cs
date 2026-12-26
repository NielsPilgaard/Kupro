using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kupro.Api.Data;
using Kupro.Api.Features.Attachments;
using Kupro.Api.Features.Exports;
using Kupro.Api.Features.Feedback;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Tokens;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Kupro.Cli;
using Kupro.Import.Kupro;
using Kupro.Import.Snapshot;
using Kupro.Tests.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using CliApp = Kupro.Cli.Cli;

namespace Kupro.Tests.Features;

/// <summary>
/// Task 047 §2 and §4: feedback keys, and the anonymous intake that turns a widget's report into an issue. Members and
/// every agent surface see the masked copy; Owners see the raw one on the web (D2).
/// </summary>
[Collection(nameof(StorageTests))]
public sealed partial class FeedbackTests(PostgresFixture postgres, StorageFixture storage)
    : ApiTestBase(postgres, Settings(storage)), IClassFixture<StorageFixture>
{
    private const string Site = "https://shop.example.com";
    private const string OwnSite = "https://app.kupro.example";
    private const string Own = "/api/v1/me/feedback";
    private static readonly byte[] Masked = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 1, 1, 1];
    private static readonly byte[] Raw = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 2, 2, 2, 2];

    private HttpClient _owner = null!;
    private TestUser _ownerUser = null!;
    private WorkspaceSummary _workspace = null!;
    private string Ws => $"/api/v1/workspaces/{_workspace.Slug}";

    private static Dictionary<string, string?> Settings(StorageFixture storage) =>
        new(storage.Settings) { ["Feedback:ReportsPerReporterPerHour"] = "2", ["Api:PublicUrl"] = OwnSite + "/" };

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        (_owner, _workspace, _ownerUser) = await NewWorkspaceAsync();
        await ReadAsync<ProjectResponse>(await _owner.PostAsJsonAsync($"{Ws}/projects", new CreateProjectRequest("WEB", "Website"), Json.Options, Ct),
            HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_report_from_an_allowed_site_becomes_a_feedback_issue_in_the_keys_project()
    {
        var key = await CreateKeyAsync("shop.example.com");

        var received = await ReadAsync<FeedbackReceived>(await SendAsync(key.Key, Site, Report()), HttpStatusCode.Created);

        received.Reference.ShouldBe("WEB-1");
        var issue = await GetAsync<IssueDetail>(_owner, $"{Ws}/issues/WEB-1");
        issue.Title.ShouldBe("The board drops cards one column too far");
        issue.Labels.ShouldBe(["feedback"]);
        issue.CreatedBy.Name.ShouldBe(FeedbackKeyService.AgentName);
        var body = issue.Description!;
        body.ShouldContain("Mail me at [email], my CPR is [CPR] and my phone [phone].");
        body.ShouldNotContain("jane@example.com");
        body.ShouldContain("Marked spot: 25 % from the left, 75 % from the top.");
        body.ShouldContain("- Page: `/:shop/basket`");
        body.ShouldContain("- Browser: Firefox 133 on Windows 11");
        body.ShouldContain("- Screen: 1440 × 900, ×2, dark");
        body.ShouldContain("- plan: pro");
        body.ShouldContain("- Reporter: Jane");
        body.ShouldContain("| click | basket-submit |");
        body.ShouldContain("| error | Failed for [email] |");
        body.ShouldContain("<details><summary>Page outline</summary>");
        MaskedId(issue).ShouldNotBe(Guid.Empty);

        var feed = await GetAsync<JsonElement>(_owner, $"{Ws}/issues/WEB-1/activity");
        feed.EnumerateArray().ShouldContain(e => e.GetProperty("via").GetString() == "feedback");
        (await GetAsync<IReadOnlyList<FeedbackKeyResponse>>(_owner, $"{Ws}/feedback/keys")).Single().LastUsedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task What_the_reporter_says_it_is_becomes_a_label_and_a_priority()
    {
        var key = await CreateKeyAsync("shop.example.com");

        await ReadAsync<FeedbackReceived>(
            await SendAsync(key.Key, Site, Report() with { Kind = FeedbackKind.Bug, Priority = IssuePriority.High }), HttpStatusCode.Created);

        var issue = await GetAsync<IssueDetail>(_owner, $"{Ws}/issues/WEB-1");
        issue.Labels.ShouldBe(["bug", "feedback"], ignoreOrder: true);
        issue.Priority.ShouldBe(IssuePriority.High);
    }

    [Fact]
    public async Task A_kind_or_priority_that_doesnt_exist_is_refused()
    {
        var key = await CreateKeyAsync("shop.example.com");

        await ShouldBeProblemAsync(await SendAsync(key.Key, Site, Report() with { Kind = (FeedbackKind)42 }), HttpStatusCode.BadRequest, "report_invalid");
        await ShouldBeProblemAsync(await SendAsync(key.Key, Site, Report() with { Priority = (IssuePriority)99 }), HttpStatusCode.BadRequest, "report_invalid");
    }

    [Fact]
    public async Task Members_and_agent_surfaces_see_the_masked_copy_and_owners_the_raw_one_on_the_web()
    {
        var key = await CreateKeyAsync(Site);
        await ReadAsync<FeedbackReceived>(await SendAsync(key.Key, Site, Report()), HttpStatusCode.Created);
        var masked = MaskedId(await GetAsync<IssueDetail>(_owner, $"{Ws}/issues/WEB-1"));
        var report = await GetAsync<FeedbackReportResponse>(_owner, $"{Ws}/feedback/reports/web-1");
        var raw = report.RawScreenshot!.Value;
        report.Description.ShouldContain("jane@example.com");
        report.Reporter.ShouldBe(new FeedbackReporter("u-42", "Jane", "jane@example.com"));
        report.Mark.ShouldBe(new FeedbackMark(0.25, 0.75));
        report.Key.ShouldBe("Shop");

        (await DownloadAsync((await GetAsync<AttachmentResponse>(_owner, $"{Ws}/attachments/{raw}")).DownloadUrl!)).ShouldBe(Raw);
        var member = await JoinAsync(WorkspaceRole.Member);
        (await DownloadAsync((await GetAsync<AttachmentResponse>(member, $"{Ws}/attachments/{masked}")).DownloadUrl!)).ShouldBe(Masked);
        await ShouldBeProblemAsync(await member.GetAsync($"{Ws}/attachments/{raw}", Ct), HttpStatusCode.NotFound, "attachment_not_found");
        (await member.GetAsync($"{Ws}/feedback/reports/WEB-1", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // The Owner's own tokens, CLI login and MCP are where agents work: the raw copy isn't there, whatever the client says.
        var token = (await NewTokenAsync(_owner, new CreateApiTokenRequest("mcp", ApiTokenKind.Personal, Workspace: _workspace.Slug))).Secret;
        var script = Factory.CreateBearerClient(token);
        using var claimsWeb = new HttpRequestMessage(HttpMethod.Get, $"{Ws}/attachments/{raw}") { Headers = { { "X-Kupro-Client", "web" } } };
        await ShouldBeProblemAsync(await script.SendAsync(claimsWeb, Ct), HttpStatusCode.NotFound, "attachment_not_found");
        await ShouldBeProblemAsync(await script.GetAsync($"{Ws}/feedback/reports/WEB-1", Ct), HttpStatusCode.Forbidden, "feedback_web_only");
        var cliLogin = Factory.CreateUserClient(_ownerUser, clientId: "cli");
        await ShouldBeProblemAsync(await cliLogin.GetAsync($"{Ws}/attachments/{raw}", Ct), HttpStatusCode.NotFound, "attachment_not_found");
        await using var mcp = await ConnectMcpAsync(token);
        var hidden = await mcp.CallToolAsync("get_attachment", new Dictionary<string, object?> { ["id"] = raw }, cancellationToken: Ct);
        hidden.IsError.ShouldBe(true);
        hidden.Content.OfType<TextContentBlock>().Single().Text.ShouldContain("attachment_not_found");
        var shown = await mcp.CallToolAsync("get_attachment", new Dictionary<string, object?> { ["id"] = masked }, cancellationToken: Ct);
        shown.IsError.ShouldNotBe(true);
    }

    [Fact]
    public async Task A_hosts_own_redacted_copy_is_kept_as_sent()
    {
        var key = await CreateKeyAsync(Site);
        var request = Report() with { DescriptionRedacted = "Checkout fails for pupil [name]" };

        await ReadAsync<FeedbackReceived>(await SendAsync(key.Key, Site, request), HttpStatusCode.Created);

        var issue = await GetAsync<IssueDetail>(_owner, $"{Ws}/issues/WEB-1");
        issue.Title.ShouldBe("Checkout fails for pupil [name]");
        issue.Description!.ShouldStartWith("Checkout fails for pupil [name]\n");
        (await GetAsync<FeedbackReportResponse>(_owner, $"{Ws}/feedback/reports/WEB-1")).Description.ShouldStartWith("The board drops cards");
    }

    [Fact]
    public async Task Other_sites_unknown_keys_and_revoked_keys_are_refused()
    {
        var key = await CreateKeyAsync(Site);

        await ShouldBeProblemAsync(await SendAsync(key.Key, "https://evil.example.com", Report()), HttpStatusCode.Forbidden, "origin_not_allowed");
        await ShouldBeProblemAsync(await SendAsync(key.Key, null, Report()), HttpStatusCode.Forbidden, "origin_not_allowed");
        await ShouldBeProblemAsync(await SendAsync("kfb_pub_nope", Site, Report()), HttpStatusCode.Unauthorized, "feedback_key_invalid");
        await ShouldBeProblemAsync(await SendAsync(null, Site, Report()), HttpStatusCode.Unauthorized, "feedback_key_invalid");

        (await _owner.DeleteAsync($"{Ws}/feedback/keys/{key.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ShouldBeProblemAsync(await SendAsync(key.Key, Site, Report()), HttpStatusCode.Unauthorized, "feedback_key_invalid");
        using var anonymous = Factory.CreateClient();
        await ShouldBeProblemAsync(await anonymous.GetAsync($"/api/v1/feedback/config?key={key.Key}", Ct), HttpStatusCode.Unauthorized, "feedback_key_invalid");
        await ShouldBeProblemAsync(await _owner.PatchAsJsonAsync($"{Ws}/feedback/keys/{key.Id}", new UpdateFeedbackKeyRequest(Name: "Again"), Json.Options, Ct),
            HttpStatusCode.Conflict, "feedback_key_revoked");
        (await GetAsync<IReadOnlyList<FeedbackKeyResponse>>(_owner, $"{Ws}/feedback/keys")).Single().RevokedAt.ShouldNotBeNull();
        (await GetAsync<IssuePage>(_owner, $"{Ws}/issues")).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_widget_reads_its_button_from_the_key_and_any_site_may_ask_first()
    {
        var key = await CreateKeyAsync(Site);
        await ReadAsync<FeedbackKeyResponse>(await _owner.PatchAsJsonAsync($"{Ws}/feedback/keys/{key.Id}",
            new UpdateFeedbackKeyRequest(Position: FeedbackPosition.BottomLeft, ButtonText: "Report a bug", Accent: "#B3393B"), Json.Options, Ct));

        using var anonymous = Factory.CreateClient();
        var config = await anonymous.GetAsync($"/api/v1/feedback/config?key={key.Key}", Ct);
        (await ReadAsync<FeedbackAppearance>(config)).ShouldBe(
            new FeedbackAppearance(FeedbackTrigger.Floating, FeedbackPosition.BottomLeft, "Report a bug", "#b3393b"));
        config.Headers.CacheControl!.MaxAge.ShouldBe(TimeSpan.FromMinutes(5));

        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/v1/feedback")
        {
            Headers =
            {
                { "Origin", "https://anywhere.example" },
                { "Access-Control-Request-Method", "POST" },
                { "Access-Control-Request-Headers", "content-type,x-kupro-feedback-key" },
            },
        };
        var allowed = await anonymous.SendAsync(preflight, Ct);
        allowed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        allowed.Headers.GetValues("Access-Control-Allow-Origin").ShouldBe(["https://anywhere.example"]);

        await ReadAsync<FeedbackKeyResponse>(await _owner.PatchAsJsonAsync($"{Ws}/feedback/keys/{key.Id}",
            new UpdateFeedbackKeyRequest(ButtonText: "", Accent: ""), Json.Options, Ct));
        var cleared = await GetAsync<IReadOnlyList<FeedbackKeyResponse>>(_owner, $"{Ws}/feedback/keys");
        cleared.Single().Appearance.ShouldBe(new FeedbackAppearance(FeedbackTrigger.Floating, FeedbackPosition.BottomLeft, null, null));
    }

    [Fact]
    public async Task A_key_is_seen_only_when_its_button_loads_on_one_of_its_sites()
    {
        var key = await CreateKeyAsync(Site);
        using var anonymous = Factory.CreateClient();

        async Task<FeedbackKeyResponse> LoadFromAsync(string? origin)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/feedback/config?key={key.Key}");
            if (origin is not null)
            {
                request.Headers.Add("Origin", origin);
            }

            (await anonymous.SendAsync(request, Ct)).EnsureSuccessStatusCode();
            return (await GetAsync<IReadOnlyList<FeedbackKeyResponse>>(_owner, $"{Ws}/feedback/keys")).Single();
        }

        (await LoadFromAsync(null)).LastSeenAt.ShouldBeNull();
        (await LoadFromAsync("https://elsewhere.example.com")).LastSeenAt.ShouldBeNull();
        var seen = await LoadFromAsync(Site);
        seen.LastSeenAt.ShouldNotBeNull();
        seen.LastUsedAt.ShouldBeNull();
        (await LoadFromAsync(Site)).LastSeenAt.ShouldBe(seen.LastSeenAt, "a second load within 10 minutes writes nothing");

        // Being seen on one site says nothing about another: it holds while sites are added, not once one goes.
        const string Other = "https://other.example.com";
        async Task<FeedbackKeyResponse> AllowAsync(params string[] origins) => await ReadAsync<FeedbackKeyResponse>(
            await _owner.PatchAsJsonAsync($"{Ws}/feedback/keys/{key.Id}", new UpdateFeedbackKeyRequest(Origins: origins), Json.Options, Ct));
        (await AllowAsync(Site, Other)).LastSeenAt.ShouldBe(seen.LastSeenAt);
        (await AllowAsync(Other)).LastSeenAt.ShouldBeNull();
        (await LoadFromAsync(Site)).LastSeenAt.ShouldBeNull();
        (await LoadFromAsync(Other)).LastSeenAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_reporter_past_the_hourly_limit_is_told_to_wait()
    {
        var key = await CreateKeyAsync(Site);

        await ReadAsync<FeedbackReceived>(await SendAsync(key.Key, Site, Report()), HttpStatusCode.Created);
        await ReadAsync<FeedbackReceived>(await SendAsync(key.Key, Site, Report()), HttpStatusCode.Created);
        await ShouldBeProblemAsync(await SendAsync(key.Key, Site, Report()), HttpStatusCode.TooManyRequests, "feedback_rate_limited");

        var someoneElse = Report() with { Reporter = new FeedbackReporter("u-7", "Bo") };
        await ReadAsync<FeedbackReceived>(await SendAsync(key.Key, Site, someoneElse), HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_screenshot_must_be_the_image_it_says_and_a_report_needs_words()
    {
        var key = await CreateKeyAsync(Site);
        var notPng = Report() with { Screenshot = new FeedbackScreenshot("image/png", "GIF89a, not a png"u8.ToArray()) };

        await ShouldBeProblemAsync(await SendAsync(key.Key, Site, notPng), HttpStatusCode.BadRequest, "screenshot_invalid");
        (await SendAsync(key.Key, Site, Report() with { Description = "" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await SendAsync(key.Key, Site, Report() with { Mark = new FeedbackMark(1.5, 0) })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var nullAction = """{"description":"x","actions":[null]}""";
        var nullExtra = """{"description":"x","context":{"extra":{"plan":null}}}""";
        await ShouldBeProblemAsync(await SendRawAsync(key.Key, nullAction), HttpStatusCode.BadRequest, "actions_invalid");
        (await SendRawAsync(key.Key, nullExtra)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var words = Report() with { Screenshot = null, Mark = null, Actions = null, Context = null, Outline = null, Reporter = null };
        await ReadAsync<FeedbackReceived>(await SendAsync(key.Key, Site, words), HttpStatusCode.Created);
        var issue = await GetAsync<IssueDetail>(_owner, $"{Ws}/issues/WEB-1");
        issue.Description!.ShouldNotContain("attachment:");
        (await GetAsync<FeedbackReportResponse>(_owner, $"{Ws}/feedback/reports/WEB-1")).Reporter.ShouldBeNull();
    }

    [Fact]
    public async Task Only_owners_manage_keys_and_sites_are_https_or_localhost()
    {
        var created = await CreateKeyAsync("Shop.Example.com/", "http://localhost:5173", "https://shop.example.com");
        created.Origins.ShouldBe(["https://shop.example.com", "http://localhost:5173"]);
        created.Key.ShouldStartWith(FeedbackKey.Prefix);
        created.Project.ShouldBe("WEB");

        await ShouldBeProblemAsync(await _owner.PostAsJsonAsync($"{Ws}/feedback/keys",
            new CreateFeedbackKeyRequest("Plain", "WEB", ["http://shop.example.com"]), Json.Options, Ct), HttpStatusCode.BadRequest, "origin_invalid");
        await ShouldBeProblemAsync(await _owner.PostAsJsonAsync($"{Ws}/feedback/keys",
            new CreateFeedbackKeyRequest("Path", "WEB", ["https://shop.example.com/basket"]), Json.Options, Ct), HttpStatusCode.BadRequest, "origin_invalid");
        await ShouldBeProblemAsync(await _owner.PostAsJsonAsync($"{Ws}/feedback/keys",
            new CreateFeedbackKeyRequest("Nowhere", "NOPE", [Site]), Json.Options, Ct), HttpStatusCode.NotFound, "project_not_found");

        var member = await JoinAsync(WorkspaceRole.Member);
        (await member.GetAsync($"{Ws}/feedback/keys", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await member.PostAsJsonAsync($"{Ws}/feedback/keys", new CreateFeedbackKeyRequest("Mine", "WEB", [Site]), Json.Options, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task An_owner_manages_keys_with_the_cli()
    {
        var token = (await NewTokenAsync(_owner, new CreateApiTokenRequest("cli", ApiTokenKind.Personal, Workspace: _workspace.Slug))).Secret;

        var (exit, output, error) = await RunCliAsync(token, json: true,
            "feedback", "keys", "create", "--name", "Shop", "--project", "web", "--origin", "shop.example.com", "--origin", "http://localhost:5173",
            "--position", "bottom-left", "--button-text", "Bug?");
        exit.ShouldBe(0, error);
        var key = JsonElement.Parse(output);
        key.GetProperty("origins").EnumerateArray().Select(o => o.GetString()).ShouldBe(["https://shop.example.com", "http://localhost:5173"]);
        key.GetProperty("appearance").GetProperty("position").GetString().ShouldBe("bottomLeft");
        key.GetProperty("statusEmails").GetBoolean().ShouldBeTrue();
        var id = key.GetProperty("id").GetString()!;

        (exit, output, error) = await RunCliAsync(token, json: false, "feedback", "keys", "update", id, "--trigger", "none", "--origin", "shop.example.com", "--status-emails", "false",
            "--notify", "daily", "--notify-at", "14:30");
        exit.ShouldBe(0, error);
        output.ShouldContain("Updated Shop.");

        (exit, output, error) = await RunCliAsync(token, json: false, "feedback", "keys", "list");
        exit.ShouldBe(0, error);
        output.ShouldContain(key.GetProperty("key").GetString()!);
        output.ShouldContain("https://shop.example.com");
        output.ShouldContain("daily 14:30 UTC");
        output.ShouldNotContain("localhost");
        (await GetAsync<IReadOnlyList<FeedbackKeyResponse>>(_owner, $"{Ws}/feedback/keys")).Single().StatusEmails.ShouldBeFalse();

        (exit, output, error) = await RunCliAsync(token, json: false, "feedback", "keys", "revoke", id);
        exit.ShouldBe(0, error);
        output.ShouldContain("Revoked");
        (await GetAsync<IReadOnlyList<FeedbackKeyResponse>>(_owner, $"{Ws}/feedback/keys")).Single().RevokedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task Only_the_widget_files_as_the_feedback_agent()
    {
        var reserved = await _owner.PostAsJsonAsync("/api/v1/tokens",
            new CreateApiTokenRequest("widget", ApiTokenKind.Agent, FeedbackKeyService.AgentName, Workspace: _workspace.Slug), Json.Options, Ct);
        reserved.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        using var spoof = new HttpRequestMessage(HttpMethod.Post, $"{Ws}/issues")
        {
            Content = JsonContent.Create(new CreateIssueRequest("WEB", "Typed by hand"), options: Json.Options),
            Headers = { { "X-Kupro-Client", "feedback" } },
        };
        await ReadAsync<IssueDetail>(await _owner.SendAsync(spoof, Ct), HttpStatusCode.Created);
        var feed = await GetAsync<JsonElement>(_owner, $"{Ws}/issues/WEB-1/activity");
        feed.EnumerateArray().ShouldNotContain(e => e.GetProperty("via").GetString() == "feedback");
    }

    [Fact]
    public async Task Feedback_about_kupro_lands_in_the_operators_workspace_with_the_session_as_reporter()
    {
        var key = await CreateKeyAsync(OwnSite);
        UseForKupro(key.Key);
        var tester = TestUser.New("Tester");
        var client = Factory.CreateUserClient(tester);

        (await GetAsync<OwnFeedbackResponse>(client, Own)).Button.ShouldBe(key.Appearance);
        (await GetAsync<IReadOnlyList<FeedbackKeyResponse>>(_owner, $"{Ws}/feedback/keys")).Single().LastSeenAt.ShouldNotBeNull();

        // The body claims to be Jane, with a "redacted" copy that isn't: neither counts.
        var claim = Report() with { DescriptionRedacted = "Mail jane@example.com" };
        var received = await ReadAsync<FeedbackReceived>(await client.PostAsJsonAsync(Own, claim, Json.Options, Ct), HttpStatusCode.Created);

        received.Reference.ShouldBe("WEB-1");
        var issue = await GetAsync<IssueDetail>(_owner, $"{Ws}/issues/WEB-1");
        issue.Title.ShouldBe("The board drops cards one column too far");
        issue.CreatedBy.Name.ShouldBe(FeedbackKeyService.AgentName);
        issue.Description!.ShouldContain("- Reporter: Tester");
        issue.Description!.ShouldNotContain("jane@example.com");
        issue.Description!.ShouldNotContain(tester.Email);
        var report = await GetAsync<FeedbackReportResponse>(_owner, $"{Ws}/feedback/reports/WEB-1");
        report.Reporter!.Name.ShouldBe("Tester");
        report.Reporter.Email.ShouldBe(tester.Email.ToLowerInvariant());
        report.Reporter.Ref.ShouldNotBe("u-42");
        // Reporting to a workspace gives no way into it.
        (await client.GetAsync($"{Ws}/issues/WEB-1", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        await ReadAsync<FeedbackReceived>(await client.PostAsJsonAsync(Own, Report(), Json.Options, Ct), HttpStatusCode.Created);
        await ShouldBeProblemAsync(await client.PostAsJsonAsync(Own, Report(), Json.Options, Ct), HttpStatusCode.TooManyRequests, "feedback_rate_limited");
    }

    [Fact]
    public async Task Kupro_shows_no_button_and_takes_no_report_without_a_working_key()
    {
        async Task ShouldBeOffAsync()
        {
            (await GetAsync<OwnFeedbackResponse>(_owner, Own)).Button.ShouldBeNull();
            await ShouldBeProblemAsync(await _owner.PostAsJsonAsync(Own, Report(), Json.Options, Ct), HttpStatusCode.Forbidden, "feedback_off");
        }

        await ShouldBeOffAsync();
        UseForKupro("kfb_pub_nope");
        await ShouldBeOffAsync();

        // A key for another site only: Kupro's own address isn't one of its sites.
        var key = await CreateKeyAsync(Site);
        UseForKupro(key.Key);
        await ShouldBeOffAsync();

        await ReadAsync<FeedbackKeyResponse>(await _owner.PatchAsJsonAsync($"{Ws}/feedback/keys/{key.Id}",
            new UpdateFeedbackKeyRequest(Origins: [Site, OwnSite]), Json.Options, Ct));
        (await GetAsync<OwnFeedbackResponse>(_owner, Own)).Button.ShouldNotBeNull();

        (await _owner.DeleteAsync($"{Ws}/feedback/keys/{key.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ShouldBeOffAsync();
        (await GetAsync<IssuePage>(_owner, $"{Ws}/issues")).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task Kupro_shows_no_button_while_the_feedback_agent_is_deactivated()
    {
        UseForKupro((await CreateKeyAsync(OwnSite)).Key);
        var agent = (await GetAsync<List<MemberResponse>>(_owner, $"{Ws}/members")).Single(m => m.Kind == MemberKind.Agent);
        (await GetAsync<OwnFeedbackResponse>(_owner, Own)).Button.ShouldNotBeNull();

        (await _owner.PostAsync($"{Ws}/members/{agent.Id}/deactivate", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await GetAsync<OwnFeedbackResponse>(_owner, Own)).Button.ShouldBeNull();

        // The next key takes the agent over again.
        await CreateKeyAsync(Site);
        (await GetAsync<OwnFeedbackResponse>(_owner, Own)).Button.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_report_filed_before_the_database_failed_keeps_its_screenshots_and_is_answered()
    {
        var key = await CreateKeyAsync(OwnSite);
        await using var app = Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.ConfigureDbContext<KuproDbContext>(o => o.AddInterceptors(new FailAfterReportCommit()))));
        app.Services.GetRequiredService<IOptions<FeedbackOptions>>().Value.Key = key.Key;
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", KuproApiFactory.CreateJwt(_ownerUser));

        var received = await ReadAsync<FeedbackReceived>(await client.PostAsJsonAsync(Own, Report(), Json.Options, Ct), HttpStatusCode.Created);

        received.Reference.ShouldBe("WEB-1");
        var masked = MaskedId(await GetAsync<IssueDetail>(_owner, $"{Ws}/issues/WEB-1"));
        (await DownloadAsync((await GetAsync<AttachmentResponse>(_owner, $"{Ws}/attachments/{masked}")).DownloadUrl!)).ShouldBe(Masked);
    }

    /// <summary>Fails every read of a context once it has committed a feedback report.</summary>
    private sealed class FailAfterReportCommit : DbCommandInterceptor, IDbTransactionInterceptor
    {
        private readonly ConcurrentDictionary<DbContextId, bool> _committed = new();

        public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<FeedbackReport>().Any())
            {
                _committed[eventData.Context.ContextId] = true;
            }

            return Task.CompletedTask;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) =>
            _committed.ContainsKey(eventData.Context!.ContextId)
                ? throw new InvalidOperationException("The database went away.")
                : ValueTask.FromResult(result);
    }

    [Fact]
    public async Task Colleagues_on_one_address_dont_use_up_each_others_reports_about_kupro()
    {
        UseForKupro((await CreateKeyAsync(OwnSite)).Key);
        Factory.Services.GetRequiredService<IOptions<FeedbackOptions>>().Value.ReportsPerAddressPerHour = 1;

        foreach (var name in new[] { "Ann", "Bo" })
        {
            var client = Factory.CreateUserClient(TestUser.New(name));
            await ReadAsync<FeedbackReceived>(await client.PostAsJsonAsync(Own, Report(), Json.Options, Ct), HttpStatusCode.Created);
        }
    }

    [Fact]
    public async Task Only_a_signed_in_person_reports_about_kupro()
    {
        UseForKupro((await CreateKeyAsync(OwnSite)).Key);

        using var anonymous = Factory.CreateClient();
        (await anonymous.GetAsync(Own, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsJsonAsync(Own, Report(), Json.Options, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var agent = Factory.CreateBearerClient((await NewTokenAsync(_owner,
            new CreateApiTokenRequest("bot", ApiTokenKind.Agent, "claude", Workspace: _workspace.Slug))).Secret);
        (await agent.PostAsJsonAsync(Own, Report(), Json.Options, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await GetAsync<IssuePage>(_owner, $"{Ws}/issues")).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_export_keeps_the_raw_screenshot_but_an_import_of_it_leaves_it_behind()
    {
        var key = await CreateKeyAsync(Site);
        await ReadAsync<FeedbackReceived>(await SendAsync(key.Key, Site, Report()), HttpStatusCode.Created);
        var masked = MaskedId(await GetAsync<IssueDetail>(_owner, $"{Ws}/issues/WEB-1"));

        using var zip = new MemoryStream();
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<WorkspaceContext>().SetForSystem(_workspace.Id);
            await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>().CreateDbContextAsync(Ct);
            await ExportWriter.WriteAsync(zip, db, Factory.Services.GetRequiredService<ObjectStorage>(), DateTimeOffset.UtcNow, Ct);
        }

        zip.Position = 0;
        using var source = await KuproExportConnector.OpenAsync(zip, Ct);
        var attachments = await source.ReadAsync(new ReadScope(), null, Ct).OfType<SourceAttachment>().ToListAsync(Ct);
        attachments.ShouldHaveSingleItem().Id.ShouldBe(masked.ToString());
    }

    [Fact]
    public async Task A_deactivated_widget_agent_is_taken_over_by_the_next_key_and_never_takes_an_agent_place()
    {
        var first = await CreateKeyAsync(Site);
        var agent = (await GetAsync<List<MemberResponse>>(_owner, $"{Ws}/members")).Single(m => m.Kind == MemberKind.Agent);
        agent.Name.ShouldBe(FeedbackKeyService.AgentName);
        (await GetAsync<WorkspaceResponse>(_owner, Ws)).Agents.ShouldBe(0);
        (await _owner.PostAsync($"{Ws}/members/{agent.Id}/deactivate", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ShouldBeProblemAsync(await SendAsync(first.Key, Site, Report()), HttpStatusCode.Unauthorized, "feedback_key_invalid");

        await CreateKeyAsync(Site);

        (await GetAsync<List<MemberResponse>>(_owner, $"{Ws}/members")).Single(m => m.Id == agent.Id).Status.ShouldBe(MemberStatus.Active);
        await ReadAsync<FeedbackReceived>(await SendAsync(first.Key, Site, Report()), HttpStatusCode.Created);
    }

    [Theory]
    [InlineData("blåbær.dk", "https://xn--blbr-roah.dk")]
    [InlineData("https://xn--blbr-roah.dk/", "https://xn--blbr-roah.dk")]
    [InlineData("http://localhost:5173", "http://localhost:5173")]
    [InlineData("HTTPS://Shop.Example.com:443", "https://shop.example.com")]
    [InlineData("https://shop.example.com:8443", "https://shop.example.com:8443")]
    [InlineData("http://127.0.0.1:5173", "http://127.0.0.1:5173")]
    [InlineData("http://shop.example.com", null)]
    [InlineData("https://shop.example.com/basket", null)]
    [InlineData("null", null)]
    public void Sites_are_compared_as_browsers_send_them(string site, string? expected) =>
        FeedbackKeyService.NormalizeOrigin(site).ShouldBe(expected);

    [Theory]
    [InlineData("Ring 12 34 56 78 or +45 12345678", "Ring [phone] or [phone]")]
    [InlineData("CPR 0101901234 and 010190-1234", "CPR [CPR] and [CPR]")]
    [InlineData("Card 4111 1111 1111 1111 expired", "Card [card] expired")]
    [InlineData("Write to jane.doe+kupro@example.co.uk", "Write to [email]")]
    [InlineData("Due 2026-12-18 on KUP-12, build 1.2.3, 404 after 1200 ms", "Due 2026-12-18 on KUP-12, build 1.2.3, 404 after 1200 ms")]
    public void Redaction_replaces_personal_data_and_leaves_dates_keys_and_numbers(string text, string expected) =>
        FeedbackRedaction.Redact(text).ShouldBe(expected);

    [Fact]
    public void The_title_is_the_first_line_cut_at_a_word()
    {
        FeedbackIssue.Title("\n  Checkout fails  \nmore").ShouldBe("Checkout fails");
        var long_ = string.Join(' ', Enumerable.Repeat("word", 40));
        var title = FeedbackIssue.Title(long_);
        title.Length.ShouldBeLessThanOrEqualTo(120);
        title.ShouldEndWith("word…");
    }

    /// <summary>The operator's setting: the key Kupro's own button reports through.</summary>
    private void UseForKupro(string key) => Factory.Services.GetRequiredService<IOptions<FeedbackOptions>>().Value.Key = key;

    private static FeedbackRequest Report() => new(
        "The board drops cards one column too far\nMail me at jane@example.com, my CPR is 010190-1234 and my phone 12 34 56 78.",
        Screenshot: new FeedbackScreenshot("image/png", Masked, Raw),
        Mark: new FeedbackMark(0.25, 0.75),
        Actions:
        [
            new FeedbackAction(DateTimeOffset.UtcNow.AddSeconds(-5), FeedbackActionKind.Route, "/:shop/basket"),
            new FeedbackAction(DateTimeOffset.UtcNow.AddSeconds(-3), FeedbackActionKind.Click, "basket-submit"),
            new FeedbackAction(DateTimeOffset.UtcNow.AddSeconds(-2), FeedbackActionKind.Error, "Failed for jane@example.com"),
        ],
        Context: new FeedbackContext("Firefox 133", "Windows 11", 1440, 900, 2, "dark", "da-DK", "Europe/Copenhagen", "/:shop/basket", "4.2.0",
            new Dictionary<string, string> { ["plan"] = "pro" }),
        Outline: """{"landmarks":["main"],"buttons":["basket-submit"]}""",
        Reporter: new FeedbackReporter("u-42", "Jane", "Jane@Example.com"));

    private async Task<FeedbackKeyResponse> CreateKeyAsync(params string[] origins) =>
        await ReadAsync<FeedbackKeyResponse>(await _owner.PostAsJsonAsync($"{Ws}/feedback/keys",
            new CreateFeedbackKeyRequest("Shop", "WEB", origins), Json.Options, Ct), HttpStatusCode.Created);

    private async Task<HttpResponseMessage> SendAsync(string? key, string? origin, FeedbackRequest request)
    {
        using var anonymous = Factory.CreateClient();
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/v1/feedback") { Content = JsonContent.Create(request, options: Json.Options) };
        if (key is not null)
        {
            message.Headers.Add(FeedbackIntakeService.KeyHeader, key);
        }

        if (origin is not null)
        {
            message.Headers.Add("Origin", origin);
        }

        var response = await anonymous.SendAsync(message, Ct);
        await response.Content.LoadIntoBufferAsync(Ct);
        return response;
    }

    private async Task<HttpResponseMessage> SendRawAsync(string key, string json)
    {
        using var anonymous = Factory.CreateClient();
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/v1/feedback")
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
            Headers = { { FeedbackIntakeService.KeyHeader, key }, { "Origin", Site } },
        };
        var response = await anonymous.SendAsync(message, Ct);
        await response.Content.LoadIntoBufferAsync(Ct);
        return response;
    }

    private static Guid MaskedId(IssueDetail issue) =>
        Guid.Parse(AttachmentRef().Match(issue.Description!).Groups[1].Value);

    private static async Task<byte[]> DownloadAsync(string url)
    {
        using var http = new HttpClient();
        return await http.GetByteArrayAsync(url, Ct);
    }

    private async Task<HttpClient> JoinAsync(WorkspaceRole role)
    {
        var user = TestUser.New("Joiner");
        var client = Factory.CreateUserClient(user);
        var invited = await ReadAsync<MemberResponse>(await _owner.PostAsJsonAsync($"{Ws}/members",
            new InviteMemberRequest(user.Email, role), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<WorkspaceSummary>(await client.PostAsync($"/api/v1/invites/{invited.Id}/accept", null, Ct));
        return client;
    }

    private async Task<McpClient> ConnectMcpAsync(string token)
    {
        var http = Factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
        }, http, ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, cancellationToken: Ct);
    }

    private async Task<(int Exit, string Out, string Error)> RunCliAsync(string token, bool json, params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var config = new CliConfig { InMemory = true, Url = "http://localhost", Token = token, Workspace = _workspace.Slug };
        CliApp.Runtime.Value = new CliRuntime(config, stdout, stderr, Factory.Server.CreateHandler(), json, null);
        var exit = await CliApp.BuildRoot().Parse(args)
            .InvokeAsync(new System.CommandLine.InvocationConfiguration { Error = stderr, Output = stdout }, Ct);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    [GeneratedRegex(@"\(attachment:([0-9a-f-]{36})\)")]
    private static partial Regex AttachmentRef();
}
