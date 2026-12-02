using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kupro.Api.Data;
using Kupro.Api.Features.Beta;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Operators;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Tokens;
using Kupro.Api.Features.Workspaces;
using Kupro.Cli;
using Kupro.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using CliApp = Kupro.Cli.Cli;

namespace Kupro.Tests.Features;

/// <summary>
/// The private beta (task 040): waitlist, invites, the workspace gate and the operator backoffice, configured as on
/// hosted Kupro. One class, so the retention test's purge never runs alongside another waitlist test.
/// </summary>
public sealed partial class BetaTests(PostgresFixture postgres) : ApiTestBase(postgres, new Dictionary<string, string?>
{
    ["Beta:InviteOnly"] = "true",
    ["Beta:SiteUrl"] = "https://site.test",
    ["Beta:WaitlistRequestsPerHour"] = "1000",
    ["Members:AgentsPerSeat"] = "1",
    ["Members:GuestsPerSeat"] = "5",
})
{
    private const string Consent = "Kupro may keep my email to invite me to the beta.";

    private readonly RecordingEmail _email = new();
    private readonly TestClock _clock = new();
    private WebApplicationFactory<Program> _app = null!;
    private HttpClient _operator = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _app = Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton<IEmailSender>(_email);
            s.AddSingleton<TimeProvider>(_clock);
        }));
        _operator = Client(KuproApiFactory.CreateJwt(TestUser.New("Olga Operator"), realmRoles: ["kupro-operator"]));
    }

    public override async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await base.DisposeAsync();
    }

    [Fact]
    public async Task Waitlist_answers_the_same_202_for_new_listed_and_invited_emails()
    {
        var address = NewEmail();
        var anonymous = _app.CreateClient();

        var first = await JoinAsync(anonymous, address, currentTool: CurrentTool.Jira);
        var bodies = new List<string> { await first.Content.ReadAsStringAsync(Ct) };
        first.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var confirmMail = _email.To(address).ShouldHaveSingleItem();
        confirmMail.Subject.ShouldContain("Confirm");

        // Again before confirming: the answers change, and no second email within the cooldown.
        var again = await JoinAsync(anonymous, address, teamSize: TeamSize.SixToTwenty);
        bodies.Add(await again.Content.ReadAsStringAsync(Ct));
        _email.To(address).Count.ShouldBe(1);

        await ReadAsync<WaitlistConfirmed>(await anonymous.PostAsJsonAsync("/api/v1/waitlist/confirm",
            new WaitlistLinkRequest(Link(confirmMail, "confirm")), Json.Options, Ct));
        await ShouldBeProblemAsync(await anonymous.PostAsJsonAsync("/api/v1/waitlist/confirm",
            new WaitlistLinkRequest(Link(confirmMail, "confirm")), Json.Options, Ct), HttpStatusCode.NotFound, "link_invalid");

        // Listed and confirmed: nothing changes, nothing is sent.
        bodies.Add(await (await JoinAsync(anonymous, address, currentTool: CurrentTool.Trello)).Content.ReadAsStringAsync(Ct));
        var row = (await WaitlistAsync($"q={Uri.EscapeDataString(address)}")).Items.ShouldHaveSingleItem();
        row.Status.ShouldBe(WaitlistStatus.Waiting);
        row.CurrentTool.ShouldBe(CurrentTool.Jira);
        row.TeamSize.ShouldBe(TeamSize.SixToTwenty);

        // Invited: still the same answer, and still nothing sent but the invite.
        await InviteAsync(new CreateBetaInvitesRequest(EntryIds: [row.EntryId!.Value]));
        bodies.Add(await (await JoinAsync(anonymous, address)).Content.ReadAsStringAsync(Ct));
        _email.To(address).Count.ShouldBe(2);
        bodies.Distinct().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_repeat_sign_up_resends_the_confirmation_after_the_cooldown()
    {
        var address = NewEmail();
        var anonymous = _app.CreateClient();
        await JoinAsync(anonymous, address);
        _clock.Advance(BetaService.ResendAfter + TimeSpan.FromMinutes(1));
        await JoinAsync(anonymous, address);

        var mails = _email.To(address);
        mails.Count.ShouldBe(2);
        await ShouldBeProblemAsync(await anonymous.PostAsJsonAsync("/api/v1/waitlist/confirm",
            new WaitlistLinkRequest(Link(mails[0], "confirm")), Json.Options, Ct), HttpStatusCode.NotFound, "link_invalid");
        await ReadAsync<WaitlistConfirmed>(await anonymous.PostAsJsonAsync("/api/v1/waitlist/confirm",
            new WaitlistLinkRequest(Link(mails[1], "confirm")), Json.Options, Ct));
    }

    [Fact]
    public async Task Unconfirmed_entries_go_after_7_days_and_uninvited_ones_12_months_after_confirming()
    {
        var anonymous = _app.CreateClient();
        var (unconfirmed, waiting, invited) = (NewEmail(), NewEmail(), NewEmail());
        await JoinAsync(anonymous, unconfirmed);
        await ConfirmedAsync(waiting);
        var invitedEntry = await ConfirmedAsync(invited);
        await InviteAsync(new CreateBetaInvitesRequest(EntryIds: [invitedEntry]));
        var (_, _, holder) = await AcceptAsync(invited);

        await PurgeAsync(TimeSpan.FromDays(6));
        (await EntryEmailsAsync()).ShouldContain(unconfirmed);

        await PurgeAsync(TimeSpan.FromDays(8));
        var left = await EntryEmailsAsync();
        left.ShouldNotContain(unconfirmed);
        left.ShouldContain(waiting);

        await PurgeAsync(TimeSpan.FromDays(366));
        (await EntryEmailsAsync()).ShouldNotContain(waiting);
        // The accepted one lives on as the account's invite record, answers included.
        var accepted = (await WaitlistAsync($"q={Uri.EscapeDataString(invited)}")).Items.ShouldHaveSingleItem();
        accepted.Status.ShouldBe(WaitlistStatus.Accepted);
        accepted.CurrentTool.ShouldBe(CurrentTool.AzureDevOps);
        (await GetAsync<BetaStatus>(holder, "/api/v1/beta")).CanCreateWorkspace.ShouldBeTrue();
    }

    [Fact]
    public async Task The_removal_link_deletes_the_entry_and_unused_invites_at_once()
    {
        var address = NewEmail();
        var anonymous = _app.CreateClient();
        var entry = await ConfirmedAsync(address);
        await InviteAsync(new CreateBetaInvitesRequest(EntryIds: [entry]));
        var invite = _email.To(address).Last();

        (await anonymous.PostAsJsonAsync("/api/v1/waitlist/remove", new WaitlistLinkRequest(Link(invite, "remove")), Json.Options, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await WaitlistAsync($"q={Uri.EscapeDataString(address)}")).Items.ShouldBeEmpty();
        (await GetAsync<OperatorInvitePage>(_operator, $"/api/v1/operator/invites?q={Uri.EscapeDataString(address)}")).Items.ShouldBeEmpty();
        await ShouldBeProblemAsync(await Client(KuproApiFactory.CreateJwt(TestUser.New())).PostAsJsonAsync("/api/v1/beta/invites/claim",
            new WaitlistLinkRequest(Link(invite, "token")), Json.Options, Ct), HttpStatusCode.NotFound, "invite_invalid");
        // The log keeps the action, not the address.
        (await GetAsync<OperatorLogPage>(_operator, "/api/v1/operator/actions?limit=200")).Items
            .ShouldNotContain(a => a.Email == address);
        await ShouldBeProblemAsync(await anonymous.PostAsJsonAsync("/api/v1/waitlist/remove",
            new WaitlistLinkRequest("not-ours"), Json.Options, Ct), HttpStatusCode.BadRequest, "link_invalid");
    }

    [Fact]
    public async Task Creating_a_workspace_needs_a_bound_invite_and_one_invite_makes_one_workspace()
    {
        var user = TestUser.New();
        var client = Client(KuproApiFactory.CreateJwt(user));
        await ShouldBeProblemAsync(await CreateWorkspaceAsync(client), HttpStatusCode.Forbidden, "beta_invite_required");
        (await GetAsync<BetaStatus>(client, "/api/v1/beta")).ShouldBe(new BetaStatus(true, false, false, false));

        await InviteAsync(new CreateBetaInvitesRequest(Email: user.Email, Language: "da", Note: "Met at Driving IT"));
        var mail = _email.To(user.Email).ShouldHaveSingleItem();
        mail.Subject.ShouldBe("Din plads i Kupros beta er klar");
        await ReadAsync<BetaStatus>(await client.PostAsJsonAsync("/api/v1/beta/invites/claim",
            new WaitlistLinkRequest(Link(mail, "token")), Json.Options, Ct));

        var created = await ReadAsync<WorkspaceSummary>(await CreateWorkspaceAsync(client), HttpStatusCode.Created);
        await ShouldBeProblemAsync(await CreateWorkspaceAsync(client), HttpStatusCode.Forbidden, "beta_invite_required");

        // Joining a workspace as an invited member is never gated.
        var member = TestUser.New();
        await ReadAsync<MemberResponse>(await client.PostAsJsonAsync($"/api/v1/workspaces/{created.Slug}/members",
            new InviteMemberRequest(member.Email, WorkspaceRole.Member), Json.Options, Ct), HttpStatusCode.Created);
        var memberClient = Client(KuproApiFactory.CreateJwt(member));
        var invite = (await GetAsync<List<InviteResponse>>(memberClient, "/api/v1/invites")).ShouldHaveSingleItem();
        await ReadAsync<WorkspaceSummary>(await memberClient.PostAsync($"/api/v1/invites/{invite.MemberId}/accept", null, Ct));

        var detail = await GetAsync<OperatorWorkspaceDetail>(_operator, $"/api/v1/operator/workspaces/{created.Slug}");
        detail.Workspace.BetaSince.ShouldNotBeNull();
        detail.Workspace.Owners.ShouldBe([user.Email]);
        detail.Workspace.Seats.ShouldBe(2);
        detail.Invite!.Status.ShouldBe(BetaInviteStatus.Used);
        detail.Invite.Note.ShouldBe("Met at Driving IT");
    }

    [Fact]
    public async Task The_cli_gets_beta_invite_required_too()
    {
        var (exit, _, error) = await CliAsync(KuproApiFactory.CreateJwt(TestUser.New()), "workspace", "create", "w-" + Guid.NewGuid().ToString("N")[..12]);

        exit.ShouldNotBe(0);
        error.ShouldContain("beta_invite_required");
    }

    [Fact]
    public async Task An_operator_works_the_beta_from_the_cli_and_the_invitee_accepts_there()
    {
        var operatorJwt = KuproApiFactory.CreateJwt(TestUser.New("Olga Operator"), "cli", ["kupro-operator"]);
        var invitee = TestUser.New();
        var inviteeJwt = KuproApiFactory.CreateJwt(invitee, "cli");

        var sent = await CliJsonAsync(operatorJwt, "operator", "invite", "send", "--email", invitee.Email, "--note", "Met at a meetup");
        sent.GetProperty("sent")[0].GetProperty("status").GetString().ShouldBe("pending");
        var listed = await CliJsonAsync(operatorJwt, "operator", "invite", "list", "--status", "pending", "--search", invitee.Email);
        listed.GetProperty("items").EnumerateArray().ShouldHaveSingleItem().GetProperty("note").GetString().ShouldBe("Met at a meetup");
        // Its own row, not the newest: other tests in the class move their clocks ahead.
        (await CliJsonAsync(operatorJwt, "operator", "log", "--limit", "200")).GetProperty("items").EnumerateArray()
            .Where(i => i.TryGetProperty("email", out var e) && e.GetString() == invitee.Email)
            .ShouldHaveSingleItem().GetProperty("kind").GetString().ShouldBe("invite");
        (await CliJsonAsync(operatorJwt, "operator", "waitlist", "list", "--status", "waiting")).TryGetProperty("counts", out _).ShouldBeTrue();

        var link = Regex.Match(_email.To(invitee.Email).Single().Body, @"https?://\S+/beta/invite\?token=\S+|/beta/invite\?token=\S+").Value;
        (await CliJsonAsync(inviteeJwt, "beta", "accept", link)).GetProperty("canCreateWorkspace").GetBoolean().ShouldBeTrue();
        var slug = "w-" + Guid.NewGuid().ToString("N")[..12];
        (await CliAsync(inviteeJwt, "workspace", "create", slug)).Exit.ShouldBe(0);
        var shown = await CliJsonAsync(operatorJwt, "operator", "workspace", "show", slug);
        shown.GetProperty("workspace").GetProperty("owners")[0].GetString().ShouldBe(invitee.Email);

        var (exit, members, _) = await CliAsync(inviteeJwt, json: false, "member", "list", "--workspace", slug);
        exit.ShouldBe(0);
        members.ShouldContain("agents: 0 of 1");
        (await CliAsync(inviteeJwt, "operator", "workspace", "list")).Exit.ShouldNotBe(0);
    }

    [Fact]
    public async Task An_invite_binds_to_whoever_opens_it_and_a_resend_voids_the_old_link()
    {
        var address = NewEmail();
        var sent = await InviteAsync(new CreateBetaInvitesRequest(Email: address));
        var first = _email.To(address).Single();
        var resent = await ReadAsync<OperatorInvite>(await _operator.PostAsync(
            $"/api/v1/operator/invites/{sent.Sent.Single().Id}/resend", null, Ct));
        resent.Status.ShouldBe(BetaInviteStatus.Pending);
        var second = _email.To(address).Last();

        // Signed up with another email than the invite went to.
        var holder = Client(KuproApiFactory.CreateJwt(TestUser.New()));
        await ShouldBeProblemAsync(await holder.PostAsJsonAsync("/api/v1/beta/invites/claim",
            new WaitlistLinkRequest(Link(first, "token")), Json.Options, Ct), HttpStatusCode.NotFound, "invite_invalid");
        (await ReadAsync<BetaStatus>(await holder.PostAsJsonAsync("/api/v1/beta/invites/claim",
            new WaitlistLinkRequest(Link(second, "token")), Json.Options, Ct))).CanCreateWorkspace.ShouldBeTrue();
        // Opening it again is fine; another account can't take it.
        await ReadAsync<BetaStatus>(await holder.PostAsJsonAsync("/api/v1/beta/invites/claim",
            new WaitlistLinkRequest(Link(second, "token")), Json.Options, Ct));
        await ShouldBeProblemAsync(await Client(KuproApiFactory.CreateJwt(TestUser.New())).PostAsJsonAsync("/api/v1/beta/invites/claim",
            new WaitlistLinkRequest(Link(second, "token")), Json.Options, Ct), HttpStatusCode.NotFound, "invite_invalid");

        await ShouldBeProblemAsync(await _operator.PostAsync($"/api/v1/operator/invites/{resent.Id}/resend", null, Ct),
            HttpStatusCode.Conflict, "invite_not_pending");
        await ShouldBeProblemAsync(await _operator.PostAsJsonAsync("/api/v1/operator/invites",
            new CreateBetaInvitesRequest(Email: address), Json.Options, Ct), HttpStatusCode.Conflict, "already_invited");
    }

    [Fact]
    public async Task An_invite_link_stops_working_after_30_days_until_resent()
    {
        var address = NewEmail();
        var sent = (await InviteAsync(new CreateBetaInvitesRequest(Email: address))).Sent.Single();
        _clock.Advance(TimeSpan.FromDays(BetaMail.InviteDays + 1));
        var holder = Client(KuproApiFactory.CreateJwt(TestUser.New()));
        await ShouldBeProblemAsync(await holder.PostAsJsonAsync("/api/v1/beta/invites/claim",
            new WaitlistLinkRequest(Link(_email.To(address).Single(), "token")), Json.Options, Ct), HttpStatusCode.NotFound, "invite_invalid");
        (await GetAsync<OperatorInvitePage>(_operator, $"/api/v1/operator/invites?status=expired&q={Uri.EscapeDataString(address)}"))
            .Items.ShouldHaveSingleItem().Id.ShouldBe(sent.Id);

        await ReadAsync<OperatorInvite>(await _operator.PostAsync($"/api/v1/operator/invites/{sent.Id}/resend", null, Ct));
        await ReadAsync<BetaStatus>(await holder.PostAsJsonAsync("/api/v1/beta/invites/claim",
            new WaitlistLinkRequest(Link(_email.To(address).Last(), "token")), Json.Options, Ct));
    }

    [Fact]
    public async Task A_signed_in_person_joins_with_their_verified_email_and_skips_the_confirmation()
    {
        var user = TestUser.New();
        var client = Client(KuproApiFactory.CreateJwt(user));

        var status = await ReadAsync<BetaStatus>(await client.PostAsJsonAsync("/api/v1/beta/waitlist",
            new JoinWaitlistSignedInRequest("en", "Join the waitlist with " + user.Email), Json.Options, Ct));

        status.ShouldBe(new BetaStatus(true, false, true, true));
        _email.To(user.Email).ShouldBeEmpty();
        (await WaitlistAsync($"q={Uri.EscapeDataString(user.Email)}")).Items.ShouldHaveSingleItem().Status.ShouldBe(WaitlistStatus.Waiting);
    }

    [Fact]
    public async Task Operator_endpoints_refuse_people_api_tokens_and_other_clients()
    {
        var operatorUser = TestUser.New();
        var operatorJwt = KuproApiFactory.CreateJwt(operatorUser, realmRoles: ["kupro-operator"]);
        var operatorClient = Client(operatorJwt);
        var (_, workspace) = await InvitedWorkspaceAsync(operatorUser);
        var personal = await NewTokenAsync(operatorClient, new("laptop", ApiTokenKind.Personal));
        var agent = await NewTokenAsync(operatorClient, new("bot", ApiTokenKind.Agent, "ops-bot", null, workspace.Slug));

        (await operatorClient.GetAsync("/api/v1/operator/workspaces", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        foreach (var bearer in new[]
                 {
                     KuproApiFactory.CreateJwt(TestUser.New()),
                     KuproApiFactory.CreateJwt(TestUser.New(), realmRoles: ["kupro-admin"]),
                     KuproApiFactory.CreateJwt(operatorUser, clientId: "some-dcr-client", realmRoles: ["kupro-operator"]),
                     personal.Secret,
                     agent.Secret,
                 })
        {
            var client = Client(bearer);
            foreach (var url in new[] { "workspaces", $"workspaces/{workspace.Slug}", "waitlist", "invites", "actions" })
            {
                (await client.GetAsync($"/api/v1/operator/{url}", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, url);
            }

            (await client.PostAsJsonAsync("/api/v1/operator/invites", new CreateBetaInvitesRequest(Email: NewEmail()), Json.Options, Ct))
                .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        // An operator is no member: workspace routes stay closed to them.
        await ShouldBeProblemAsync(await _operator.GetAsync($"/api/v1/workspaces/{workspace.Slug}", Ct),
            HttpStatusCode.NotFound, "workspace_not_found");
    }

    [Fact]
    public async Task Operator_responses_hold_counts_and_metadata_never_workspace_content()
    {
        var owner = TestUser.New();
        var (client, workspace) = await InvitedWorkspaceAsync(owner);
        const string secret = "Quarterly layoffs plan";
        await ReadAsync<ProjectResponse>(await client.PostAsJsonAsync($"/api/v1/workspaces/{workspace.Slug}/projects",
            new CreateProjectRequest("SEC", secret), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<IssueDetail>(await client.PostAsJsonAsync($"/api/v1/workspaces/{workspace.Slug}/issues",
            new CreateIssueRequest("SEC", secret), Json.Options, Ct), HttpStatusCode.Created);

        var list = await _operator.GetStringAsync($"/api/v1/operator/workspaces?q={workspace.Slug}", Ct);
        var detail = await _operator.GetStringAsync($"/api/v1/operator/workspaces/{workspace.Slug}", Ct);
        list.ShouldNotContain(secret);
        detail.ShouldNotContain(secret);
        var row = JsonSerializer.Deserialize<OperatorWorkspacePage>(list, Json.Options)!.Items.ShouldHaveSingleItem();
        row.LastActivity.ShouldNotBeNull();
        row.AgentLimit.ShouldBe(1);

        // The shape itself: a new field on these DTOs has to be added here on purpose.
        Properties(typeof(OperatorWorkspace)).ShouldBe(["Id", "Name", "Slug", "CreatedAt", "Owners", "Seats", "Guests", "Agents",
            "AgentLimit", "BetaSince", "AiSpendEuro", "OwnAiKey", "LastActivity"], ignoreOrder: true);
        Properties(typeof(OperatorWorkspaceDetail)).ShouldBe(["Workspace", "Invite", "Actions"], ignoreOrder: true);
        Properties(typeof(OperatorInvite)).ShouldBe(["Id", "Email", "Language", "Note", "FromWaitlist", "SentAt", "ExpiresAt",
            "InvitedBy", "Status", "AcceptedAt", "UsedAt", "WorkspaceSlug"], ignoreOrder: true);
        Properties(typeof(OperatorLogEntry)).ShouldBe(["Id", "At", "Operator", "Kind", "Email", "WorkspaceSlug", "Note"], ignoreOrder: true);
        Properties(typeof(OperatorWaitlistRow)).ShouldBe(["EntryId", "InviteId", "Email", "Language", "TeamSize", "CurrentTool",
            "AiAgents", "SwitchReason", "JoinedAt", "ConfirmedAt", "InvitedAt", "AcceptedAt", "Status"], ignoreOrder: true);
    }

    [Fact]
    public async Task Every_operator_write_leaves_an_action_row()
    {
        var (a, b) = (await ConfirmedAsync(NewEmail()), await ConfirmedAsync(NewEmail()));
        var unconfirmed = NewEmail();
        await JoinAsync(_app.CreateClient(), unconfirmed);
        var unconfirmedId = (await WaitlistAsync($"q={Uri.EscapeDataString(unconfirmed)}")).Items.Single().EntryId!.Value;
        var before = (await GetAsync<OperatorLogPage>(_operator, "/api/v1/operator/actions")).Total;

        var batch = await InviteAsync(new CreateBetaInvitesRequest(EntryIds: [a, b, unconfirmedId], Note: "Batch 1"));
        batch.Sent.Count.ShouldBe(2);
        batch.Skipped.ShouldBe(1);
        var invite = batch.Sent[0];
        await ReadAsync<OperatorInvite>(await _operator.PostAsync($"/api/v1/operator/invites/{invite.Id}/resend", null, Ct));
        (await _operator.DeleteAsync($"/api/v1/operator/invites/{invite.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await _operator.DeleteAsync($"/api/v1/operator/invites/{invite.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Only this test's rows: other tests in the class move their clocks ahead, so their actions sort first.
        var log = await GetAsync<OperatorLogPage>(_operator, "/api/v1/operator/actions?limit=200");
        log.Total.ShouldBe(before + 4);
        var mine = log.Items.Where(i => i.Email == invite.Email).ToList();
        mine.Select(i => i.Kind).ShouldBe([OperatorActionKind.VoidInvite, OperatorActionKind.ResendInvite, OperatorActionKind.Invite]);
        var other = log.Items.Where(i => i.Email == batch.Sent[1].Email).ShouldHaveSingleItem();
        other.Kind.ShouldBe(OperatorActionKind.Invite);
        mine.Append(other).ShouldAllBe(i => i.Operator == "Olga Operator");
        mine[^1].Note.ShouldBe("Batch 1");
        other.Note.ShouldBe("Batch 1");
    }

    [Fact]
    public async Task The_waitlist_view_filters_by_status_and_answers()
    {
        var tool = NewEmail();
        await ConfirmedAsync(tool, CurrentTool.Linear, AiAgentUse.Yes, "da");

        var page = await WaitlistAsync($"status=waiting&currentTool=linear&aiAgents=yes&language=da&q={Uri.EscapeDataString(tool)}");
        var row = page.Items.ShouldHaveSingleItem();
        row.Email.ShouldBe(tool);
        row.SwitchReason.ShouldBe("Our agents need an API");
        page.Counts.Waiting.ShouldBeGreaterThan(0);
        (await WaitlistAsync($"status=invited&q={Uri.EscapeDataString(tool)}")).Items.ShouldBeEmpty();
        (await WaitlistAsync($"currentTool=jira&q={Uri.EscapeDataString(tool)}")).Items.ShouldBeEmpty();
    }

    // --- helpers ---

    private Task<(int Exit, string Out, string Error)> CliAsync(string bearer, params string[] args) => CliAsync(bearer, json: true, args);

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

    private async Task<JsonElement> CliJsonAsync(string bearer, params string[] args)
    {
        var (exit, output, error) = await CliAsync(bearer, args);
        exit.ShouldBe(0, error);
        return JsonElement.Parse(output);
    }

    private HttpClient Client(string bearer)
    {
        var client = _app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return client;
    }

    private static string NewEmail() => $"{Guid.NewGuid():N}@beta.test";

    private static Task<HttpResponseMessage> JoinAsync(
        HttpClient client, string address, TeamSize? teamSize = null, CurrentTool? currentTool = null, AiAgentUse? aiAgents = null,
        string language = "en", string? why = null) =>
        client.PostAsJsonAsync("/api/v1/waitlist",
            new JoinWaitlistRequest(address, language, true, Consent, teamSize, currentTool, aiAgents, why), Json.Options, Ct);

    /// <summary>Joins and confirms; returns the entry id.</summary>
    private async Task<Guid> ConfirmedAsync(
        string address, CurrentTool tool = CurrentTool.AzureDevOps, AiAgentUse agents = AiAgentUse.Sometimes, string language = "en")
    {
        var anonymous = _app.CreateClient();
        (await JoinAsync(anonymous, address, TeamSize.TwoToFive, tool, agents, language, "Our agents need an API"))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await ReadAsync<WaitlistConfirmed>(await anonymous.PostAsJsonAsync("/api/v1/waitlist/confirm",
            new WaitlistLinkRequest(Link(_email.To(address).Last(), "confirm")), Json.Options, Ct));
        return (await WaitlistAsync($"q={Uri.EscapeDataString(address)}")).Items.Single().EntryId!.Value;
    }

    /// <summary>Opens the last invite sent to the address as a new user; returns their client.</summary>
    private async Task<(TestUser User, string Jwt, HttpClient Client)> AcceptAsync(string address)
    {
        var user = TestUser.New();
        var jwt = KuproApiFactory.CreateJwt(user);
        var client = Client(jwt);
        await ReadAsync<BetaStatus>(await client.PostAsJsonAsync("/api/v1/beta/invites/claim",
            new WaitlistLinkRequest(Link(_email.To(address).Last(), "token")), Json.Options, Ct));
        return (user, jwt, client);
    }

    /// <summary>An operator invite to the user's email, accepted, and a workspace created with it.</summary>
    private async Task<(HttpClient Client, WorkspaceSummary Workspace)> InvitedWorkspaceAsync(TestUser user)
    {
        var client = Client(KuproApiFactory.CreateJwt(user));
        await InviteAsync(new CreateBetaInvitesRequest(Email: user.Email));
        await ReadAsync<BetaStatus>(await client.PostAsJsonAsync("/api/v1/beta/invites/claim",
            new WaitlistLinkRequest(Link(_email.To(user.Email).Last(), "token")), Json.Options, Ct));
        return (client, await ReadAsync<WorkspaceSummary>(await CreateWorkspaceAsync(client), HttpStatusCode.Created));
    }

    private static Task<HttpResponseMessage> CreateWorkspaceAsync(HttpClient client) =>
        client.PostAsJsonAsync("/api/v1/workspaces",
            new CreateWorkspaceRequest("Beta", "w-" + Guid.NewGuid().ToString("N")[..12]), Json.Options, Ct);

    private async Task<BetaInvitesSent> InviteAsync(CreateBetaInvitesRequest request) =>
        await ReadAsync<BetaInvitesSent>(await _operator.PostAsJsonAsync("/api/v1/operator/invites", request, Json.Options, Ct),
            HttpStatusCode.Created);

    private Task<OperatorWaitlistPage> WaitlistAsync(string query) =>
        GetAsync<OperatorWaitlistPage>(_operator, "/api/v1/operator/waitlist?limit=200&" + query);

    private async Task PurgeAsync(TimeSpan later)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>().CreateDbContextAsync(Ct);
        await BetaService.PurgeAsync(db, _clock.GetUtcNow() + later, Ct);
    }

    private async Task<List<string>> EntryEmailsAsync()
    {
        await using var scope = _app.Services.CreateAsyncScope();
        await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>().CreateDbContextAsync(Ct);
        return await db.WaitlistEntries.Select(e => e.Email).ToListAsync(Ct);
    }

    /// <summary>The token after <c>step=</c> in a link in the email.</summary>
    private static string Link(EmailMessage message, string step)
    {
        var match = Regex.Match(message.Body, $@"[?&]{step}=([^\s&]+)");
        match.Success.ShouldBeTrue($"no {step} link in: {message.Body}");
        return Uri.UnescapeDataString(match.Groups[1].Value);
    }

    private static string[] Properties(Type type) =>
        [.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.Name != "EqualityContract").Select(p => p.Name)];

    private sealed class RecordingEmail : IEmailSender
    {
        private readonly ConcurrentQueue<EmailMessage> _sent = new();

        public List<EmailMessage> To(string address) => [.. _sent.Where(m => m.To == address)];

        public Task SendAsync(EmailMessage message, CancellationToken ct)
        {
            _sent.Enqueue(message);
            return Task.CompletedTask;
        }
    }

    private sealed class TestClock : TimeProvider
    {
        private TimeSpan _offset;

        public void Advance(TimeSpan by) => _offset += by;

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + _offset;
    }
}
