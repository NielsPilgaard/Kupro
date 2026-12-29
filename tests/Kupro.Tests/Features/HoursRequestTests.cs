using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kupro.Api.Data;
using Kupro.Api.Features.Ai;
using Kupro.Api.Features.Beta;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Operators;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Realtime;
using Kupro.Api.Features.Tokens;
using Kupro.Api.Features.Workspaces;
using Kupro.Cli;
using Kupro.Tests.Infrastructure;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using CliApp = Kupro.Cli.Cli;

namespace Kupro.Tests.Features;

/// <summary>
/// Task 043: beta workspaces ask for more AI hours, the operator grants or declines, and the usage report for pricing.
/// One hour is worth €1 and a seat gets one hour, as in <see cref="MeetingBudgetTests"/>: each utterance's audio is 50
/// cents and its extraction 2. Most tests write the month's spend straight into the ledger. Each test runs in its own
/// month, because the report reads every workspace's month and all test classes share one database.
/// </summary>
public sealed class HoursRequestTests(PostgresFixture postgres) : ApiTestBase(postgres, Settings)
{
    private const string OperatorEmail = "operator@kupro.test";

    private static readonly Dictionary<string, string?> Settings = new()
    {
        ["MeetingAgent:Budget:HoursPerSeat"] = "1",
        ["MeetingAgent:Budget:EuroPerHour"] = "1",
        ["MeetingAgent:Budget:DailyCeilingEuro"] = "100",
        ["MeetingAgent:Transcription:Endpoint"] = "https://speech.test/v1",
        ["MeetingAgent:Transcription:Model"] = "speech",
        ["MeetingAgent:Transcription:ApiKey"] = "kupro-key",
        ["MeetingAgent:Extraction:Endpoint"] = "https://llm.test/v1",
        ["MeetingAgent:Extraction:Model"] = "llm",
        ["MeetingAgent:Extraction:ApiKey"] = "kupro-key",
        ["MeetingAgent:Transcription:EuroPerAudioMinute"] = "3",
        ["MeetingAgent:Extraction:EuroPerMillionInputTokens"] = "10",
        ["MeetingAgent:Extraction:EuroPerMillionOutputTokens"] = "20",
    };

    private readonly TestClock _clock = new();
    private readonly RecordingEmail _email = new();
    private WebApplicationFactory<Program> _app = null!;
    private HttpClient _operator = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _app = Beta();
        _operator = Client(_app, KuproApiFactory.CreateJwt(TestUser.New("Olga Operator"), realmRoles: ["kupro-operator"]));
    }

    public override async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await base.DisposeAsync();
    }

    [Fact]
    public async Task Asking_is_for_the_beta_from_80_percent_and_not_for_guests()
    {
        _clock.Now = Copenhagen(2032, 1, 10, 9);
        await using var selfHosted = WithFakes(Factory);
        var (owner, ws) = await WorkspaceAsync(_app);
        var guest = Client(_app, KuproApiFactory.CreateJwt(await JoinAsync(owner, ws, WorkspaceRole.Guest)));
        await SpendAsync(ws, 90);

        var hosted = Client(selfHosted, owner.DefaultRequestHeaders.Authorization!.Parameter!);
        var off = (await SettingsAsync(hosted, ws)).Usage!;
        off.CanRequest.ShouldBeFalse();
        off.Request.ShouldBeNull();
        await ShouldBeProblemAsync(await AskAsync(hosted, ws), HttpStatusCode.NotFound, "hours_requests_off");

        await SpendAsync(ws, 79);
        (await SettingsAsync(owner, ws)).Usage!.CanRequest.ShouldBeFalse();
        await ShouldBeProblemAsync(await AskAsync(owner, ws), HttpStatusCode.Conflict, "hours_not_low");

        await SpendAsync(ws, 80);
        (await SettingsAsync(owner, ws)).Usage!.CanRequest.ShouldBeTrue();
        (await AskAsync(guest, ws)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await RequestsAsync(ws)).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_first_request_is_granted_at_once_and_later_ones_wait_for_the_operator()
    {
        _clock.Now = Copenhagen(2032, 2, 10, 9);
        var (owner, ws) = await WorkspaceAsync(_app);
        var asker = await JoinAsync(owner, ws, WorkspaceRole.Member);
        var billing = await JoinAsync(owner, ws, WorkspaceRole.Member, billing: true);
        var guest = await JoinAsync(owner, ws, WorkspaceRole.Guest);
        var member = Client(_app, KuproApiFactory.CreateJwt(asker));
        // Three seats: 3 hours, 300 cents. The 80 % email went out already.
        await SpendAsync(ws, 240, warned80: _clock.Now.AddHours(-1));

        var first = await ReadAsync<HoursRequestState>(await AskAsync(member, ws, "Planning week"));

        // Half of 3 hours, rounded up.
        first.Status.ShouldBe(HoursRequestStatus.Granted);
        first.HoursGranted.ShouldBe(2);
        first.Automatic.ShouldBeTrue();
        first.YouAsked.ShouldBeTrue();
        first.AskedBy.ShouldBe("Joiner");
        var usage = (await SettingsAsync(owner, ws)).Usage!;
        usage.HoursIncluded.ShouldBe(3);
        usage.HoursGranted.ShouldBe(2);
        usage.HoursUsed.ShouldBe(2.4);
        usage.CanRequest.ShouldBeFalse("240 of 500 cents");
        usage.Request!.YouAsked.ShouldBeFalse();
        (await UsageRowAsync(ws)).Warned80At.ShouldBeNull();
        _email.To(OperatorEmail).ShouldHaveSingleItem().Subject.ShouldBe("Hours request from Acme: granted 2 h automatically");
        foreach (var person in new[] { asker.Email, billing.Email, Owner(ws) })
        {
            var mail = _email.To(person).ShouldHaveSingleItem();
            mail.Subject.ShouldBe("Kupro added 2 AI hours to Acme");
            mail.Body.ShouldNotContain("microphone", customMessage: "240 of 300 cents: the microphone never stopped");
        }

        _email.To(guest.Email).ShouldBeEmpty();

        // 80 % of the new total: the owner asks, and the same month's request reopens for the operator.
        await SpendAsync(ws, 400);
        (await SettingsAsync(owner, ws)).Usage!.CanRequest.ShouldBeTrue();
        var reopened = await ReadAsync<HoursRequestState>(await AskAsync(owner, ws));
        reopened.Status.ShouldBe(HoursRequestStatus.Open);
        reopened.Askers.ShouldBe(2);
        reopened.HoursGranted.ShouldBe(2);
        reopened.Automatic.ShouldBeFalse();
        _email.To(OperatorEmail).Count.ShouldBe(2);
        _email.To(OperatorEmail)[1].Subject.ShouldBe("Hours request from Acme");
        var queued = (await QueueAsync("open")).Single(r => r.WorkspaceSlug == ws);
        queued.Askers.Select(a => a.Name).ShouldBe(["Joiner", "Test User"]);
        queued.Askers[0].Note.ShouldBe("Planning week");
        queued.Grants.ShouldHaveSingleItem().By.ShouldBeNull();
        (queued.Seats, queued.HoursIncluded, queued.HoursGranted, queued.HoursUsed).ShouldBe((3, 3.0, 2, 4.0));

        // The grant ended with the month, and the next month's first ask waits: only a workspace's first is automatic.
        _clock.Now = Copenhagen(2032, 3, 10, 9);
        var next = (await SettingsAsync(owner, ws)).Usage!;
        next.HoursGranted.ShouldBe(0);
        next.HoursIncluded.ShouldBe(3);
        next.Request.ShouldBeNull();
        await SpendAsync(ws, 240);
        var waiting = await ReadAsync<HoursRequestState>(await AskAsync(member, ws));
        (waiting.Status, waiting.HoursGranted).ShouldBe((HoursRequestStatus.Open, 0));
        _email.To(OperatorEmail).Count.ShouldBe(3);
    }

    [Fact]
    public async Task People_asking_at_once_join_one_request()
    {
        _clock.Now = Copenhagen(2032, 4, 10, 9);
        await using var app = Beta(o => o.FirstGrantPercent = 0);
        var (owner, ws) = await WorkspaceAsync(app);
        var people = new List<HttpClient> { owner };
        for (var i = 0; i < 2; i++)
        {
            people.Add(Client(app, KuproApiFactory.CreateJwt(await JoinAsync(owner, ws, WorkspaceRole.Member))));
        }

        await SpendAsync(ws, 280);

        var asked = await Task.WhenAll(people.Concat(people).Select(c => AskAsync(c, ws)));

        asked.ShouldAllBe(r => r.StatusCode == HttpStatusCode.OK);
        var request = (await RequestsAsync(ws)).ShouldHaveSingleItem();
        request.Status.ShouldBe(HoursRequestStatus.Open);
        request.Askers.Count.ShouldBe(3);
        request.Grants.ShouldBeEmpty();
        _email.To(OperatorEmail).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_grant_brings_the_microphone_back_at_once_and_ends_on_the_first()
    {
        _clock.Now = Copenhagen(2032, 5, 10, 9);
        await using var app = Beta(o => o.FirstGrantPercent = 0);
        var (owner, ws) = await WorkspaceAsync(app);
        var meeting = await StartAsync(owner, ws);
        await AudioAsync(owner, ws, meeting);
        await AudioAsync(owner, ws, meeting);
        await ShouldBeProblemAsync(await PostAudioAsync(owner, ws, meeting), HttpStatusCode.Conflict, "meeting_budget_spent");
        _email.To(Owner(ws)).Count(m => m.Subject.Contains("used up", StringComparison.Ordinal)).ShouldBe(1);

        var asked = await ReadAsync<HoursRequestState>(await AskAsync(owner, ws, "Sprint planning tomorrow"));
        asked.Status.ShouldBe(HoursRequestStatus.Open);
        var id = (await RequestsAsync(ws)).Single().Id;
        var granted = await ReadAsync<OperatorHoursRequest>(await _operator.PostAsJsonAsync(
            $"/api/v1/operator/hours-requests/{id}/grant", new GrantHoursRequest(2, "Good luck with the sprint"), Json.Options, Ct));

        granted.Status.ShouldBe(HoursRequestStatus.Granted);
        granted.Grants.ShouldHaveSingleItem().ShouldBe(new OperatorHoursGrant(2, "Olga Operator", _clock.Now, "Good luck with the sprint"));
        granted.RanOutAt.ShouldNotBeNull();
        // A retried grant (the answer lost on the way) can't add the hours twice: only an open request takes a grant.
        await ShouldBeProblemAsync(await _operator.PostAsJsonAsync($"/api/v1/operator/hours-requests/{id}/grant",
            new GrantHoursRequest(2, "Good luck with the sprint"), Json.Options, Ct), HttpStatusCode.Conflict, "hours_request_not_open");
        (await RequestsAsync(ws)).Single().Grants.ShouldHaveSingleItem();
        var usage = (await SettingsAsync(owner, ws)).Usage!;
        (usage.HoursIncluded, usage.HoursGranted, usage.Spent).ShouldBe((1.0, 2.0, false));
        usage.Request!.Reply.ShouldBe("Good luck with the sprint");
        var decision = _email.To(Owner(ws)).Single(m => m.Subject.StartsWith("Kupro added", StringComparison.Ordinal));
        decision.Subject.ShouldBe("Kupro added 2 AI hours to Acme");
        decision.Body.ShouldContain("1 June");
        decision.Body.ShouldContain("the microphone works again");

        // 102 of 300 cents now. The warnings start over and count against the total: 154 and 206 are quiet, 258 is
        // past 80 % and 310 used up.
        int Warnings(string start) => _email.To(Owner(ws)).Count(m => m.Subject.StartsWith(start, StringComparison.Ordinal));
        var eightyBefore = Warnings("80%");
        (await AudioAsync(owner, ws, meeting)).Extractor.ShouldBe(ExtractorKind.Model);
        await AudioAsync(owner, ws, meeting);
        Warnings("80%").ShouldBe(eightyBefore);
        await AudioAsync(owner, ws, meeting);
        Warnings("80%").ShouldBe(eightyBefore + 1);
        await AudioAsync(owner, ws, meeting);
        await ShouldBeProblemAsync(await PostAudioAsync(owner, ws, meeting), HttpStatusCode.Conflict, "meeting_budget_spent");
        _email.To(Owner(ws)).Count(m => m.Subject.Contains("used up", StringComparison.Ordinal)).ShouldBe(2);

        var logged = (await GetAsync<OperatorLogPage>(_operator, "/api/v1/operator/actions?limit=200")).Items
            .Where(a => a.WorkspaceSlug == ws).ShouldHaveSingleItem();
        (logged.Kind, logged.Note, logged.Operator).ShouldBe((OperatorActionKind.GrantHours, "2 h: Good luck with the sprint", "Olga Operator"));

        _clock.Now = Copenhagen(2032, 6, 1, 0).AddMinutes(30);
        var reset = (await SettingsAsync(owner, ws)).Usage!;
        (reset.HoursIncluded, reset.HoursGranted, reset.HoursUsed, reset.Spent).ShouldBe((1.0, 0.0, 0.0, false));
        reset.Request.ShouldBeNull();
        await AudioAsync(owner, ws, await StartAsync(owner, ws));
    }

    [Fact]
    public async Task A_decline_needs_a_reply_emails_each_person_once_and_holds_for_the_month()
    {
        _clock.Now = Copenhagen(2032, 7, 10, 9);
        await using var app = Beta(o => o.FirstGrantPercent = 0);
        var (owner, ws) = await WorkspaceAsync(app);
        var asker = await JoinAsync(owner, ws, WorkspaceRole.Member, billing: true);
        var other = await JoinAsync(owner, ws, WorkspaceRole.Member);
        var guest = await JoinAsync(owner, ws, WorkspaceRole.Guest);
        var member = Client(app, KuproApiFactory.CreateJwt(asker));
        await SpendAsync(ws, 300);
        await ReadAsync<HoursRequestState>(await AskAsync(member, ws, "Two more meetings"));
        await ReadAsync<HoursRequestState>(await AskAsync(owner, ws));
        var id = (await RequestsAsync(ws)).Single().Id;
        var url = $"/api/v1/operator/hours-requests/{id}/decline";

        (await _operator.PostAsJsonAsync(url, new { note = "" }, Json.Options, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await _operator.PostAsJsonAsync(url, new { }, Json.Options, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var declined = await ReadAsync<OperatorHoursRequest>(await _operator.PostAsJsonAsync(url,
            new DeclineHoursRequest("We're full this month. Hours reset on the 1st."), Json.Options, Ct));

        declined.Status.ShouldBe(HoursRequestStatus.Declined);
        await ShouldBeProblemAsync(await _operator.PostAsJsonAsync(url, new DeclineHoursRequest("Again"), Json.Options, Ct),
            HttpStatusCode.Conflict, "hours_request_not_open");
        await ShouldBeProblemAsync(await _operator.PostAsJsonAsync($"/api/v1/operator/hours-requests/{id}/grant",
            new GrantHoursRequest(2), Json.Options, Ct), HttpStatusCode.Conflict, "hours_request_not_open");
        (await RequestsAsync(ws)).Single().Grants.ShouldBeEmpty();
        await ShouldBeProblemAsync(await AskAsync(member, ws), HttpStatusCode.Conflict, "hours_request_declined");
        await ShouldBeProblemAsync(await AskAsync(Client(app, KuproApiFactory.CreateJwt(other)), ws), HttpStatusCode.Conflict,
            "hours_request_declined");
        var usage = (await SettingsAsync(owner, ws)).Usage!;
        usage.CanRequest.ShouldBeFalse();
        (usage.Request!.Status, usage.Request.Reply).ShouldBe((HoursRequestStatus.Declined, "We're full this month. Hours reset on the 1st."));
        foreach (var person in new[] { asker.Email, Owner(ws) })
        {
            var mail = _email.To(person).ShouldHaveSingleItem();
            mail.Subject.ShouldBe("No extra AI hours for Acme this month");
            mail.Body.ShouldContain("We're full this month.");
        }

        _email.To(other.Email).ShouldBeEmpty();
        _email.To(guest.Email).ShouldBeEmpty();
        var logged = (await GetAsync<OperatorLogPage>(_operator, "/api/v1/operator/actions?limit=200")).Items
            .Where(a => a.WorkspaceSlug == ws).ShouldHaveSingleItem();
        (logged.Kind, logged.Note).ShouldBe((OperatorActionKind.DeclineHours, "We're full this month. Hours reset on the 1st."));
        await ShouldBeProblemAsync(await _operator.PostAsJsonAsync($"/api/v1/operator/hours-requests/{Guid.NewGuid()}/grant",
            new GrantHoursRequest(1), Json.Options, Ct), HttpStatusCode.NotFound, "hours_request_not_found");
        (await _operator.PostAsJsonAsync($"/api/v1/operator/hours-requests/{id}/grant", new GrantHoursRequest(101), Json.Options, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Without_an_operator_email_a_request_only_logs_and_the_people_still_hear_back()
    {
        _clock.Now = Copenhagen(2032, 8, 10, 9);
        await using var app = Beta(o => o.OperatorEmail = null);
        var (owner, ws) = await WorkspaceAsync(app);
        await SpendAsync(ws, 100);

        (await ReadAsync<HoursRequestState>(await AskAsync(owner, ws))).Status.ShouldBe(HoursRequestStatus.Granted);

        _email.To(OperatorEmail).ShouldBeEmpty();
        _email.To(Owner(ws)).ShouldHaveSingleItem().Subject.ShouldBe("Kupro added 1 AI hour to Acme");
    }

    [Fact]
    public async Task Agents_ask_for_the_person_they_act_for_and_operators_read_over_mcp_and_the_cli()
    {
        _clock.Now = Copenhagen(2032, 9, 10, 9);
        var (owner, ws) = await WorkspaceAsync(_app);
        await SpendAsync(ws, 95);
        var token = await NewTokenAsync(owner, new(Name: "Hours agent", Kind: ApiTokenKind.Agent, AgentName: "hours-agent", Workspace: ws));
        await using var mcp = await McpAsync(token.Secret);

        var asked = await CallAsync(mcp, "meeting", new() { ["action"] = "request_hours", ["text"] = "From the agent", ["workspace"] = ws });

        asked.GetProperty("request").GetProperty("status").GetString().ShouldBe("granted");
        var usage = await CallAsync(mcp, "meeting", new() { ["action"] = "usage", ["workspace"] = ws });
        usage.GetProperty("usage").GetProperty("hoursGranted").GetDouble().ShouldBe(1);
        var asker = (await RequestsAsync(ws)).Single().Askers.ShouldHaveSingleItem();
        (asker.ViaAgent, asker.Note).ShouldBe((true, "From the agent"));

        var operatorJwt = KuproApiFactory.CreateJwt(TestUser.New("Olga Operator"), "mcp", ["kupro-operator"]);
        await using var staff = await McpAsync(operatorJwt);
        var hours = await CallAsync(staff, "operator", new() { ["action"] = "hours", ["hoursStatus"] = "granted", ["limit"] = 200 });
        hours.GetProperty("items").EnumerateArray().ShouldContain(i => i.GetProperty("workspaceSlug").GetString() == ws);
        var report = await CallAsync(staff, "operator", new() { ["action"] = "usage", ["months"] = 1 });
        report.GetProperty("months")[0].GetProperty("rows").EnumerateArray().ShouldContain(r => r.GetProperty("slug").GetString() == ws);

        var cliJwt = KuproApiFactory.CreateJwt(TestUser.New("Olga Operator"), "cli", ["kupro-operator"]);
        var (exit, listed, error) = await CliAsync(cliJwt, json: true, "operator", "hours", "list", "--status", "granted", "--limit", "200");
        exit.ShouldBe(0, error);
        listed.ShouldContain(ws);
        var (csvExit, csv, _) = await CliAsync(cliJwt, json: false, "operator", "usage", "--months", "1", "--csv");
        csvExit.ShouldBe(0);
        csv.Split('\n').ShouldContain(l => l.Contains($",{ws},", StringComparison.Ordinal));
    }

    [Fact]
    public async Task People_ask_from_the_cli()
    {
        _clock.Now = Copenhagen(2032, 10, 10, 9);
        var (owner, ws) = await WorkspaceAsync(_app);
        var user = await JoinAsync(owner, ws, WorkspaceRole.Member);
        var jwt = KuproApiFactory.CreateJwt(user, "cli");
        await SpendAsync(ws, 70);

        var (low, _, lowError) = await CliAsync(jwt, json: true, "ai", "request-hours", "--workspace", ws);
        low.ShouldNotBe(0);
        lowError.ShouldContain("hours_not_low");

        await SpendAsync(ws, 170);
        var (exit, output, error) = await CliAsync(jwt, json: false, "ai", "request-hours", "--note", "Demo day", "--workspace", ws);
        exit.ShouldBe(0, error);
        output.ShouldContain("Kupro added 1 hour");
        var (_, settings, _) = await CliAsync(jwt, json: false, "meeting", "settings", "--workspace", ws);
        settings.ShouldContain("+ 1 from Kupro");
    }

    [Fact]
    public async Task Operator_hours_endpoints_refuse_people_and_every_token_and_hold_no_workspace_content()
    {
        // The tokens belong to an operator: a token never carries the role.
        var (_, workspace, operatorUser) = await NewWorkspaceAsync();
        var operatorClient = Client(_app, KuproApiFactory.CreateJwt(operatorUser, realmRoles: ["kupro-operator"]));
        var personal = await NewTokenAsync(operatorClient, new("laptop", ApiTokenKind.Personal));
        var agent = await NewTokenAsync(operatorClient, new("bot", ApiTokenKind.Agent, "ops-bot", null, workspace.Slug));
        (await operatorClient.GetAsync("/api/v1/operator/hours-requests", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        foreach (var bearer in new[]
                 {
                     KuproApiFactory.CreateJwt(TestUser.New()),
                     KuproApiFactory.CreateJwt(operatorUser, clientId: "some-dcr-client", realmRoles: ["kupro-operator"]),
                     personal.Secret,
                     agent.Secret,
                 })
        {
            var client = Client(_app, bearer);
            (await client.GetAsync("/api/v1/operator/hours-requests", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await client.GetAsync("/api/v1/operator/ai-usage", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await client.PostAsJsonAsync($"/api/v1/operator/hours-requests/{Guid.NewGuid()}/grant", new GrantHoursRequest(5), Json.Options, Ct))
                .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await client.PostAsJsonAsync($"/api/v1/operator/hours-requests/{Guid.NewGuid()}/decline", new DeclineHoursRequest("No"), Json.Options, Ct))
                .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        // Counts, names and the asker's own note to Kupro; never issues, transcripts or meetings.
        Properties(typeof(OperatorHoursRequest)).ShouldBe(["Id", "WorkspaceName", "WorkspaceSlug", "Period", "Status", "OpenedAt", "Askers",
            "Seats", "HoursIncluded", "HoursGranted", "HoursUsed", "MeetingHours", "VoiceHours", "Reached80At", "RanOutAt", "Meetings",
            "Grants", "DecidedAt", "Reply", "Months"], ignoreOrder: true);
        Properties(typeof(OperatorHoursAsker)).ShouldBe(["Name", "At", "Note", "ViaAgent"], ignoreOrder: true);
        Properties(typeof(OperatorHoursGrant)).ShouldBe(["Hours", "By", "At", "Note"], ignoreOrder: true);
        Properties(typeof(OperatorUsageMonthPoint)).ShouldBe(["Period", "HoursUsed", "HoursIncluded"], ignoreOrder: true);
        Properties(typeof(OperatorUsageRow)).ShouldBe(["Name", "Slug", "Seats", "HoursIncluded", "HoursGranted", "HoursUsed",
            "MeetingHours", "VoiceHours", "HoursPerSeat", "KuproEuro", "OwnKeyHours", "Reached80At", "RanOutAt", "Requests"], ignoreOrder: true);
    }

    [Fact]
    public async Task A_grant_retried_after_its_request_reopened_is_refused()
    {
        _clock.Now = Copenhagen(2033, 6, 10, 9);
        await using var app = Beta(o => o.FirstGrantPercent = 0);
        var (owner, ws) = await WorkspaceAsync(app);
        await SpendAsync(ws, 85);
        await ReadAsync<HoursRequestState>(await AskAsync(owner, ws));
        var id = (await RequestsAsync(ws)).Single().Id;
        var url = $"/api/v1/operator/hours-requests/{id}/grant";
        await ReadAsync<OperatorHoursRequest>(await _operator.PostAsJsonAsync(url, new GrantHoursRequest(2, GrantsSeen: 0), Json.Options, Ct));

        // 290 of 300 cents: they ask again before the operator retries a grant whose answer was lost. The request is open
        // again, but the retry saw no grants and there is one now, so it doesn't add the hours twice.
        await SpendAsync(ws, 290);
        (await ReadAsync<HoursRequestState>(await AskAsync(owner, ws))).Status.ShouldBe(HoursRequestStatus.Open);
        await ShouldBeProblemAsync(await _operator.PostAsJsonAsync(url, new GrantHoursRequest(2, GrantsSeen: 0), Json.Options, Ct),
            HttpStatusCode.Conflict, "hours_request_changed");
        (await RequestsAsync(ws)).Single().Grants.ShouldHaveSingleItem();

        // The CLI takes the grants the operator saw from the list, so running the same command again after another
        // reopen is refused, not a second grant.
        var cliJwt = KuproApiFactory.CreateJwt(TestUser.New("Olga Operator"), "cli", ["kupro-operator"]);
        var (listed, table, listError) = await CliAsync(cliJwt, json: false, "operator", "hours", "list", "--status", "open", "--limit", "200");
        listed.ShouldBe(0, listError);
        table.ShouldContain("GRANTS");
        string[] grant = ["operator", "hours", "grant", id.ToString(), "--hours", "1", "--grants-seen", "1"];
        var (exit, _, error) = await CliAsync(cliJwt, json: true, grant);
        exit.ShouldBe(0, error);
        (await RequestsAsync(ws)).Single().Grants.Count.ShouldBe(2);

        // 390 of 400 cents: reopened again before the operator, who lost the answer, runs the same command.
        await SpendAsync(ws, 390);
        (await ReadAsync<HoursRequestState>(await AskAsync(owner, ws))).Status.ShouldBe(HoursRequestStatus.Open);
        var (again, _, againError) = await CliAsync(cliJwt, json: true, grant);
        again.ShouldNotBe(0);
        againError.ShouldContain("hours_request_changed");
        (await RequestsAsync(ws)).Single().Grants.Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_decision_reaches_the_workspaces_open_pages_at_once()
    {
        // The operator's grant and decline come from outside the workspace's routes: open meeting panels hear of them
        // through realtime and refetch their usage, so the microphone comes back without a reload.
        _clock.Now = Copenhagen(2033, 7, 10, 9);
        await using var app = Beta(o => o.FirstGrantPercent = 0);
        var (owner, ws) = await WorkspaceAsync(app);
        await using var browser = await ConnectAsync(_app, owner.DefaultRequestHeaders.Authorization!.Parameter!);
        var changes = new ConcurrentQueue<ChangedEvent>();
        browser.On<ChangedEvent>("Changed", changes.Enqueue);
        (await browser.InvokeAsync<bool>("Join", ws, Ct)).ShouldBeTrue();

        await SpendAsync(ws, 100);
        await ReadAsync<HoursRequestState>(await AskAsync(owner, ws));
        var id = (await RequestsAsync(ws)).Single().Id;
        await ReadAsync<OperatorHoursRequest>(await _operator.PostAsJsonAsync($"/api/v1/operator/hours-requests/{id}/grant",
            new GrantHoursRequest(1), Json.Options, Ct));
        var granted = await NextAsync(changes);
        (granted.Topic, granted.IssueKey, granted.ActorId).ShouldBe((ChangeTopic.Meetings, null, Guid.Empty));

        await SpendAsync(ws, 200);
        await ReadAsync<HoursRequestState>(await AskAsync(owner, ws));
        await ReadAsync<OperatorHoursRequest>(await _operator.PostAsJsonAsync($"/api/v1/operator/hours-requests/{id}/decline",
            new DeclineHoursRequest("Not this month"), Json.Options, Ct));
        (await NextAsync(changes)).Topic.ShouldBe(ChangeTopic.Meetings);
    }

    [Fact]
    public async Task An_automatic_grant_reaches_the_workspaces_open_pages_at_once()
    {
        _clock.Now = Copenhagen(2033, 8, 10, 9);
        var (owner, ws) = await WorkspaceAsync(_app);
        await using var browser = await ConnectAsync(_app, owner.DefaultRequestHeaders.Authorization!.Parameter!);
        var changes = new ConcurrentQueue<ChangedEvent>();
        browser.On<ChangedEvent>("Changed", changes.Enqueue);
        (await browser.InvokeAsync<bool>("Join", ws, Ct)).ShouldBeTrue();
        await SpendAsync(ws, 100);

        (await ReadAsync<HoursRequestState>(await AskAsync(owner, ws))).Automatic.ShouldBeTrue();

        var granted = await NextAsync(changes);
        (granted.Topic, granted.IssueKey, granted.ActorId).ShouldBe((ChangeTopic.Meetings, null, Guid.Empty));
    }

    [Fact]
    public async Task An_automatic_grant_keeps_a_run_out_time_the_meter_writes_while_it_runs()
    {
        _clock.Now = Copenhagen(2033, 9, 20, 9);
        var (owner, ws) = await WorkspaceAsync(_app);
        var low = _clock.Now.AddHours(-2);
        await SpendAsync(ws, 85, warned80: low);
        var ranOut = _clock.Now.AddMinutes(-5);

        await WhileMeterWarnsAsync(ws, ranOut, async () =>
            (await ReadAsync<HoursRequestState>(await AskAsync(owner, ws))).Automatic.ShouldBeTrue());

        var kept = (await RequestsAsync(ws)).Single();
        (kept.Status, kept.Reached80At, kept.RanOutAt)
            .ShouldBe((HoursRequestStatus.Granted, (DateTimeOffset?)low, (DateTimeOffset?)ranOut));
        var usage = await UsageRowAsync(ws);
        (usage.Warned80At, usage.Warned100At).ShouldBe((null, null));
        _email.To(Owner(ws)).ShouldHaveSingleItem().Body.ShouldContain("the microphone works again");
        _email.To(OperatorEmail).ShouldHaveSingleItem().Body.ShouldContain("Ran out on 20 September.");
    }

    [Fact]
    public async Task A_grant_waits_for_the_meters_first_warning_when_only_voice_has_spent()
    {
        _clock.Now = Copenhagen(2033, 10, 20, 9);
        var (owner, ws) = await WorkspaceAsync(_app);
        await SpendAsync(ws, 100, AiFeature.Voice, seats: 1);
        var ranOut = _clock.Now.AddMinutes(-5);

        await WhileMeterWarnsAsync(ws, ranOut, async () =>
            (await ReadAsync<HoursRequestState>(await AskAsync(owner, ws))).Automatic.ShouldBeTrue());

        (await RequestsAsync(ws)).Single().RanOutAt.ShouldBe(ranOut);
        (await UsageRowAsync(ws)).Warned100At.ShouldBeNull();
    }

    [Fact]
    public async Task A_first_request_granted_at_once_still_takes_the_note_without_reopening()
    {
        _clock.Now = Copenhagen(2032, 11, 10, 9);
        var (owner, ws) = await WorkspaceAsync(_app);
        await SpendAsync(ws, 85);
        (await ReadAsync<HoursRequestState>(await AskAsync(owner, ws))).Status.ShouldBe(HoursRequestStatus.Granted);

        // 85 of 200 cents now: the note is added to the granted request, which stays granted, and nobody is emailed again.
        var noted = await ReadAsync<HoursRequestState>(await AskAsync(owner, ws, "For the demo on Friday"));

        (noted.Status, noted.HoursGranted).ShouldBe((HoursRequestStatus.Granted, 1));
        (await RequestsAsync(ws)).Single().Askers.ShouldHaveSingleItem().Note.ShouldBe("For the demo on Friday");
        _email.To(OperatorEmail).ShouldHaveSingleItem();
        _email.To(Owner(ws)).ShouldHaveSingleItem();
        await ShouldBeProblemAsync(await AskAsync(owner, ws), HttpStatusCode.Conflict, "hours_not_low");
    }

    [Fact]
    public async Task An_agent_asks_only_while_its_person_may_and_its_note_has_a_limit()
    {
        _clock.Now = Copenhagen(2032, 12, 10, 9);
        var (owner, ws) = await WorkspaceAsync(_app);
        var user = await JoinAsync(owner, ws, WorkspaceRole.Member);
        var token = await NewTokenAsync(Client(_app, KuproApiFactory.CreateJwt(user)),
            new(Name: "Hours agent", Kind: ApiTokenKind.Agent, AgentName: "hours-agent", Workspace: ws));
        await using var mcp = await McpAsync(token.Secret);
        await SpendAsync(ws, 190);

        var tooLong = await mcp.CallToolAsync("meeting",
            new Dictionary<string, object?> { ["action"] = "request_hours", ["text"] = new string('a', 501), ["workspace"] = ws }, cancellationToken: Ct);
        tooLong.IsError.ShouldBe(true);
        tooLong.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Single().Text.ShouldContain("invalid_arguments");

        // The agent's own member row keeps the Member role it was made with; the person's role now is what counts.
        var person = (await GetAsync<List<MemberResponse>>(owner, $"/api/v1/workspaces/{ws}/members")).Single(m => m.Email == user.Email);
        (await owner.PatchAsJsonAsync($"/api/v1/workspaces/{ws}/members/{person.Id}", new UpdateMemberRequest(WorkspaceRole.Guest),
            Json.Options, Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var demoted = await mcp.CallToolAsync("meeting",
            new Dictionary<string, object?> { ["action"] = "request_hours", ["workspace"] = ws }, cancellationToken: Ct);
        demoted.IsError.ShouldBe(true);
        demoted.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Single().Text.ShouldContain("insufficient_role");
        await ShouldBeProblemAsync(await AskAsync(Client(_app, token.Secret), ws), HttpStatusCode.Forbidden, "insufficient_role");
        (await RequestsAsync(ws)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_grant_keeps_a_run_out_time_the_meter_writes_while_it_runs()
    {
        _clock.Now = Copenhagen(2033, 5, 20, 9);
        await using var app = Beta(o => o.FirstGrantPercent = 0);
        var (owner, ws) = await WorkspaceAsync(app);
        await SpendAsync(ws, 85, warned80: _clock.Now.AddHours(-2));
        await ReadAsync<HoursRequestState>(await AskAsync(owner, ws));
        var id = (await RequestsAsync(ws)).Single().Id;
        var ranOut = _clock.Now.AddMinutes(-5);

        await WhileMeterWarnsAsync(ws, ranOut, async () => await ReadAsync<OperatorHoursRequest>(await _operator.PostAsJsonAsync(
            $"/api/v1/operator/hours-requests/{id}/grant", new GrantHoursRequest(1), Json.Options, Ct)));

        var kept = (await RequestsAsync(ws)).Single();
        (kept.Status, kept.RanOutAt).ShouldBe((HoursRequestStatus.Granted, (DateTimeOffset?)ranOut));
        (await UsageRowAsync(ws)).Warned100At.ShouldBeNull();
        _email.To(Owner(ws)).Single(m => m.Subject.StartsWith("Kupro added", StringComparison.Ordinal)).Body
            .ShouldContain("the microphone works again");
    }

    [Fact]
    public async Task The_usage_report_keeps_when_a_workspace_ran_out_after_a_grant_clears_the_warnings()
    {
        _clock.Now = Copenhagen(2033, 4, 20, 9);
        var (owner, ws) = await WorkspaceAsync(_app);
        var ranOut = Copenhagen(2033, 4, 18, 11);
        await SpendAsync(ws, 85, warned80: ranOut.AddDays(-3));
        await using (var db = await DbAsync())
        {
            // Not the workspace's first: this one waits for the operator.
            var id = await db.Workspaces.Where(w => w.Slug == ws).Select(w => w.Id).SingleAsync(Ct);
            db.AiHoursRequests.Add(new AiHoursRequest
            {
                Id = Guid.CreateVersion7(),
                WorkspaceId = id,
                Period = new DateOnly(2033, 3, 1),
                Status = HoursRequestStatus.Declined,
                OpenedAt = Copenhagen(2033, 3, 20, 9),
            });
            await db.SaveChangesAsync(Ct);
        }

        // Asked at 85 %; the hours run out while the request waits for the operator.
        await ReadAsync<HoursRequestState>(await AskAsync(owner, ws));
        await SpendAsync(ws, 100, warned100: ranOut);
        var request = (await RequestsAsync(ws)).Single(r => r.Period == new DateOnly(2033, 4, 1));
        request.RanOutAt.ShouldBeNull();
        await ReadAsync<OperatorHoursRequest>(await _operator.PostAsJsonAsync($"/api/v1/operator/hours-requests/{request.Id}/grant",
            new GrantHoursRequest(1), Json.Options, Ct));
        (await UsageRowAsync(ws)).Warned100At.ShouldBeNull();
        var kept = (await RequestsAsync(ws)).Single(r => r.Period == new DateOnly(2033, 4, 1));
        (kept.Reached80At, kept.RanOutAt).ShouldBe((ranOut.AddDays(-3), ranOut));

        var report = await GetAsync<OperatorAiUsage>(_operator, "/api/v1/operator/ai-usage?months=1");

        var row = report.Months[0].Rows.Single(r => r.Slug == ws);
        (row.Reached80At, row.RanOutAt).ShouldBe((ranOut.AddDays(-3), ranOut));
        _email.To(Owner(ws)).Single(m => m.Subject.StartsWith("Kupro added", StringComparison.Ordinal)).Body
            .ShouldContain("the microphone works again");
    }

    [Fact]
    public async Task The_usage_report_matches_the_ledger()
    {
        _clock.Now = Copenhagen(2033, 2, 20, 9);
        var (first, heavy) = await WorkspaceAsync(_app, "Heavy");
        var (second, light) = await WorkspaceAsync(_app, "Light");
        await JoinAsync(second, light, WorkspaceRole.Member);
        var (_, ownKey) = await WorkspaceAsync(_app, "Own key");
        await SpendAsync(heavy, 90);
        await ReadAsync<HoursRequestState>(await AskAsync(first, heavy));
        var ranOut = Copenhagen(2033, 2, 14, 15);
        await SpendAsync(heavy, 150, seats: 1, warned80: ranOut.AddDays(-2), warned100: ranOut);
        await SpendAsync(heavy, 30, AiFeature.Voice, seats: 1);
        await SpendAsync(light, 100, seats: 2);
        await SpendAsync(ownKey, 300, paidBy: AiPaidBy.Workspace, seats: 1);

        var report = await GetAsync<OperatorAiUsage>(_operator, "/api/v1/operator/ai-usage?months=2");

        (report.HoursPerSeat, report.EuroPerHour).ShouldBe((1, 1m));
        report.Months.Select(m => m.Period).ShouldBe([new DateOnly(2033, 2, 1), new DateOnly(2033, 1, 1)]);
        report.Months[1].Rows.ShouldBeEmpty();
        var month = report.Months[0];
        month.Rows.ShouldBe([
            new OperatorUsageRow("Heavy", heavy, 1, 1, 1, 1.8, 1.5, 0.3, 1.8, 1.80m, 0, ranOut.AddDays(-2), ranOut, 1),
            new OperatorUsageRow("Light", light, 2, 2, 0, 1, 1, 0, 0.5, 1.00m, 0, null, null, 0),
            new OperatorUsageRow("Own key", ownKey, 1, 1, 0, 0, 0, 0, 0, 0m, 3, null, null, 0),
        ]);
        month.Summary.ShouldBe(new OperatorUsageSummary(
            Workspaces: 3, OnKuproHours: 2, MedianHoursPerSeat: 0.5, P90HoursPerSeat: 1.8, RanOut: 1, MedianRanOutDay: 14,
            KuproEuro: 2.80m, KuproEuroPerSeat: 0.93m, Requests: 1, HoursGranted: 1));

        var queue = await GetAsync<OperatorHoursPage>(_operator, "/api/v1/operator/hours-requests?status=granted&limit=200");
        queue.HoursPerSeat.ShouldBe(1);
        queue.MedianHoursPerSeat.ShouldBe(0.5);
        var months = queue.Items.Single(r => r.WorkspaceSlug == heavy).Months;
        months.ShouldBe([
            new OperatorUsageMonthPoint(new DateOnly(2032, 12, 1), 0, 1),
            new OperatorUsageMonthPoint(new DateOnly(2033, 1, 1), 0, 1),
            new OperatorUsageMonthPoint(new DateOnly(2033, 2, 1), 1.8, 2),
        ]);
    }

    // ---------------------------------------------------------------- helpers

    private WebApplicationFactory<Program> Beta(Action<BetaOptions>? configure = null) =>
        WithFakes(Factory).WithWebHostBuilder(b => b.ConfigureTestServices(s => s.PostConfigure<BetaOptions>(o =>
        {
            o.InviteOnly = true;
            o.OperatorEmail = OperatorEmail;
            configure?.Invoke(o);
        })));

    private WebApplicationFactory<Program> WithFakes(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton<TimeProvider>(_clock);
            s.AddSingleton<IEmailSender>(_email);
            s.AddSingleton<IProposalExtractor, MeteredExtractor>();
            s.AddSingleton<ISpeechToText, TenSecondSpeech>();
        }));

    private static HttpClient Client(WebApplicationFactory<Program> app, string bearer)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return client;
    }

    /// <summary>A browser's realtime connection to <paramref name="app"/> (WebSockets, the token in the query string).</summary>
    private static async Task<HubConnection> ConnectAsync(WebApplicationFactory<Program> app, string token)
    {
        var url = new Uri(app.Server.BaseAddress, WorkspaceHub.Path + $"?access_token={Uri.EscapeDataString(token)}");
        var connection = new HubConnectionBuilder()
            .WithUrl(url, options =>
            {
                options.HttpMessageHandlerFactory = _ => app.Server.CreateHandler();
                options.Transports = HttpTransportType.WebSockets;
                options.WebSocketFactory = async (context, ct) => await app.Server.CreateWebSocketClient().ConnectAsync(context.Uri, ct);
            })
            .AddJsonProtocol(options => options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)))
            .Build();
        await connection.StartAsync(Ct);
        return connection;
    }

    /// <summary>The next change pushed, within a second.</summary>
    private static async Task<ChangedEvent> NextAsync(ConcurrentQueue<ChangedEvent> changes)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(1);
        ChangedEvent? change;
        while (!changes.TryDequeue(out change) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, Ct);
        }

        return change.ShouldNotBeNull();
    }

    private readonly Dictionary<string, string> _owners = [];

    private string Owner(string ws) => _owners[ws];

    /// <summary>A workspace created outside the beta gate (the invite flow is task 040's), used through <paramref name="app"/>.</summary>
    private async Task<(HttpClient Client, string Workspace)> WorkspaceAsync(WebApplicationFactory<Program> app, string name = "Acme")
    {
        var (owner, workspace, user) = await NewWorkspaceAsync(name);
        _owners[workspace.Slug] = user.Email;
        var client = Client(app, owner.DefaultRequestHeaders.Authorization!.Parameter!);
        await ReadAsync<ProjectResponse>(await client.PostAsJsonAsync($"/api/v1/workspaces/{workspace.Slug}/projects",
            new CreateProjectRequest("KUP", "Kupro"), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<IssueDetail>(await client.PostAsJsonAsync($"/api/v1/workspaces/{workspace.Slug}/issues",
            new CreateIssueRequest("KUP", "Render delivery plan", State: IssueState.Todo), Json.Options, Ct), HttpStatusCode.Created);
        return (client, workspace.Slug);
    }

    private async Task<TestUser> JoinAsync(HttpClient owner, string ws, WorkspaceRole role, bool billing = false)
    {
        var user = TestUser.New("Joiner");
        var invited = await ReadAsync<MemberResponse>(await owner.PostAsJsonAsync($"/api/v1/workspaces/{ws}/members",
            new InviteMemberRequest(user.Email, role, billing), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<WorkspaceSummary>(await Factory.CreateUserClient(user).PostAsync($"/api/v1/invites/{invited.Id}/accept", null, Ct));
        return user;
    }

    private static Task<HttpResponseMessage> AskAsync(HttpClient client, string ws, string? note = null) =>
        client.PostAsJsonAsync($"/api/v1/workspaces/{ws}/ai/hours-requests", new AskForHoursRequest(note), Json.Options, Ct);

    private static Task<MeetingSettingsResponse> SettingsAsync(HttpClient client, string ws) =>
        GetAsync<MeetingSettingsResponse>(client, $"/api/v1/workspaces/{ws}/meeting-settings");

    private async Task<IReadOnlyList<OperatorHoursRequest>> QueueAsync(string status) =>
        (await GetAsync<OperatorHoursPage>(_operator, $"/api/v1/operator/hours-requests?status={status}&limit=200")).Items;

    private static async Task<MeetingResponse> StartAsync(HttpClient client, string ws) =>
        await ReadAsync<MeetingResponse>(await client.PostAsJsonAsync($"/api/v1/workspaces/{ws}/meetings",
            new StartMeetingRequest("KUP"), Json.Options, Ct), HttpStatusCode.Created);

    private static Task<HttpResponseMessage> PostAudioAsync(HttpClient client, string ws, MeetingResponse meeting)
    {
        var body = new ByteArrayContent(new byte[64]);
        body.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        return client.PostAsync($"/api/v1/workspaces/{ws}/meetings/{meeting.Id}/audio", body, Ct);
    }

    private static async Task<TranscriptResult> AudioAsync(HttpClient client, string ws, MeetingResponse meeting) =>
        await ReadAsync<TranscriptResult>(await PostAudioAsync(client, ws, meeting));

    private async Task<KuproDbContext> DbAsync()
    {
        var factory = _app.Services.GetRequiredService<IDbContextFactory<KuproDbContext>>();
        return await factory.CreateDbContextAsync(Ct);
    }

    /// <summary>
    /// Sets the month's spend on one ledger row, as <see cref="MeetingBudget"/> would have recorded it. The test has no
    /// request workspace, so it reads past the tenant filter, matching on the slug.
    /// </summary>
    private async Task SpendAsync(string ws, decimal cents, AiFeature feature = AiFeature.Meetings, AiPaidBy paidBy = AiPaidBy.Kupro,
        int seats = 0, DateTimeOffset? warned80 = null, DateTimeOffset? warned100 = null)
    {
        await using var db = await DbAsync();
        var id = await db.Workspaces.Where(w => w.Slug == ws).Select(w => w.Id).SingleAsync(Ct);
        var period = MeetingBudget.Period(_clock.Now);
        var row = await db.MeetingUsage.IgnoreQueryFilters([KuproDbContext.TenantFilter])
            .SingleOrDefaultAsync(u => u.WorkspaceId == id && u.Period == period && u.PaidBy == paidBy && u.Feature == feature, Ct);
        if (row is null)
        {
            row = new MeetingUsage { WorkspaceId = id, Period = period, PaidBy = paidBy, Feature = feature };
            db.MeetingUsage.Add(row);
        }

        row.CostCents = cents;
        row.Seats = seats;
        row.Warned80At = warned80 ?? row.Warned80At;
        row.Warned100At = warned100 ?? row.Warned100At;
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>Runs <paramref name="grant"/> while the meter's 100 % warning is written but not committed yet: it must wait.</summary>
    private async Task WhileMeterWarnsAsync(string ws, DateTimeOffset ranOut, Func<Task> grant)
    {
        await using var meter = await DbAsync();
        var workspaceId = await meter.Workspaces.Where(w => w.Slug == ws).Select(w => w.Id).SingleAsync(Ct);
        var period = MeetingBudget.Period(_clock.Now);
        await using var tx = await meter.Database.BeginTransactionAsync(Ct);
        await meter.Database.ExecuteSqlAsync($"""
            INSERT INTO meeting_usage (workspace_id, period, paid_by, feature, audio_seconds, input_tokens, output_tokens, cost_cents, seats, warned100at)
            VALUES ({workspaceId}, {period}, 'Kupro', 'Meetings', 0, 0, 0, 0, 1, {ranOut})
            ON CONFLICT (workspace_id, period, paid_by, feature) DO UPDATE SET warned100at = excluded.warned100at
            """, Ct);
        var granting = grant();
        await Task.Delay(500, Ct);
        granting.IsCompleted.ShouldBeFalse("the grant waits for the meter's row");
        await tx.CommitAsync(Ct);
        await granting;
    }

    private async Task<MeetingUsage> UsageRowAsync(string ws)
    {
        await using var db = await DbAsync();
        var period = MeetingBudget.Period(_clock.Now);
        return await db.MeetingUsage.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking()
            .SingleAsync(u => u.Period == period && u.PaidBy == AiPaidBy.Kupro && u.Feature == AiFeature.Meetings
                && db.Workspaces.Any(w => w.Id == u.WorkspaceId && w.Slug == ws), Ct);
    }

    private async Task<List<AiHoursRequest>> RequestsAsync(string ws)
    {
        await using var db = await DbAsync();
        return await db.AiHoursRequests.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking()
            .Include(r => r.Askers).Include(r => r.Grants).AsSplitQuery()
            .Where(r => db.Workspaces.Any(w => w.Id == r.WorkspaceId && w.Slug == ws))
            .ToListAsync(Ct);
    }

    private async Task<(int Exit, string Out, string Error)> CliAsync(string bearer, bool json, params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var config = new CliConfig { InMemory = true, Url = "http://localhost", Token = bearer };
        CliApp.Runtime.Value = new CliRuntime(config, stdout, stderr, _app.Server.CreateHandler(), json);
        var exit = await CliApp.BuildRoot().Parse(args)
            .InvokeAsync(new System.CommandLine.InvocationConfiguration { Error = stderr, Output = stdout }, Ct);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private async Task<ModelContextProtocol.Client.McpClient> McpAsync(string token)
    {
        var http = Client(_app, token);
        var transport = new ModelContextProtocol.Client.HttpClientTransport(new ModelContextProtocol.Client.HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"),
            TransportMode = ModelContextProtocol.Client.HttpTransportMode.StreamableHttp,
        }, http, ownsHttpClient: true);
        return await ModelContextProtocol.Client.McpClient.CreateAsync(transport, cancellationToken: Ct);
    }

    private static async Task<JsonElement> CallAsync(ModelContextProtocol.Client.McpClient mcp, string tool, Dictionary<string, object?> args)
    {
        var result = await mcp.CallToolAsync(tool, args, cancellationToken: Ct);
        var text = result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Single().Text;
        result.IsError.ShouldNotBe(true, text);
        return JsonElement.Parse(text);
    }

    private static string[] Properties(Type type) =>
        [.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).Where(n => n != "EqualityContract")];

    private static DateTimeOffset Copenhagen(int year, int month, int day, int hour)
    {
        var local = new DateTime(year, month, day, hour, 0, 0, DateTimeKind.Unspecified);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class MeteredExtractor : IProposalExtractor
    {
        private static readonly KeywordProposalExtractor Keywords = new();

        public async Task<Extraction> ExtractAsync(ExtractionContext context, ModelRoute route, CancellationToken ct) =>
            new((await Keywords.ExtractAsync(context, ct)).Actions, new ModelUsage(1000, 0, 500));
    }

    private sealed class TenSecondSpeech : ISpeechToText
    {
        public Task<Transcription> TranscribeAsync(byte[] wav, string language, string? hint, ModelRoute route, CancellationToken ct) =>
            Task.FromResult(new Transcription("KUP-1 is done.", 10));
    }

    private sealed class RecordingEmail : IEmailSender
    {
        private readonly ConcurrentQueue<EmailMessage> _sent = new();

        /// <summary>Mail to one address, minus invites to workspaces.</summary>
        public List<EmailMessage> To(string address) =>
            [.. _sent.Where(m => m.To == address && !m.Subject.Contains("invited", StringComparison.OrdinalIgnoreCase))];

        public Task SendAsync(EmailMessage message, CancellationToken ct)
        {
            _sent.Enqueue(message);
            return Task.CompletedTask;
        }
    }
}
