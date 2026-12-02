using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Kupro.Api.Features.Tokens;
using Kupro.Api.Features.Workspaces;
using Kupro.Tests.Infrastructure;

namespace Kupro.Tests.Features;

/// <summary>
/// Agents included, one per seat (ADR-013, task 040), with only <c>Members:AgentsPerSeat</c> set: workspace creation
/// stays open. The beta settings are empty, as a compose file without them passes them.
/// </summary>
public sealed class AgentCapTests(PostgresFixture postgres) : ApiTestBase(postgres, new Dictionary<string, string?>
{
    ["Members:AgentsPerSeat"] = "1",
    ["Beta:InviteOnly"] = "",
    ["Beta:SiteUrl"] = "",
})
{
    [Fact]
    public async Task The_second_agent_in_a_one_seat_workspace_gets_409_with_the_cap()
    {
        var (owner, workspace, _) = await NewWorkspaceAsync();
        await NewTokenAsync(owner, new("bot", ApiTokenKind.Agent, "first-bot", null, workspace.Slug));
        // Another token for the same agent is no new agent.
        await NewTokenAsync(owner, new("bot 2", ApiTokenKind.Agent, "first-bot", null, workspace.Slug));

        var refused = await owner.PostAsJsonAsync("/api/v1/tokens",
            new CreateApiTokenRequest("bot", ApiTokenKind.Agent, "second-bot", null, workspace.Slug), Json.Options, Ct);

        await ShouldBeProblemAsync(refused, HttpStatusCode.Conflict, "agent_cap_reached");
        using var body = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
        body.RootElement.GetProperty("agents").GetInt32().ShouldBe(1);
        body.RootElement.GetProperty("agentLimit").GetInt32().ShouldBe(1);
        var detail = await GetAsync<WorkspaceResponse>(owner, $"/api/v1/workspaces/{workspace.Slug}");
        (detail.Agents, detail.AgentLimit).ShouldBe((1, 1));
    }

    [Fact]
    public async Task Existing_agents_keep_working_when_a_seat_leaves_but_no_new_one_fits()
    {
        var (owner, workspace, _) = await NewWorkspaceAsync();
        var memberId = await JoinAsMemberAsync(owner, workspace.Slug);
        // Two seats, two agents, both the owner's.
        var first = await NewTokenAsync(owner, new("bot", ApiTokenKind.Agent, "owner-bot", null, workspace.Slug));
        var third = await NewTokenAsync(owner, new("bot", ApiTokenKind.Agent, "spare-bot", null, workspace.Slug));
        // The member leaves: the cap drops to one, and both agents stay.
        (await owner.PostAsync($"/api/v1/workspaces/{workspace.Slug}/members/{memberId}/deactivate", null, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        foreach (var token in new[] { first, third })
        {
            var agent = Factory.CreateClient();
            agent.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Secret);
            (await agent.GetAsync($"/api/v1/workspaces/{workspace.Slug}", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var detail = await GetAsync<WorkspaceResponse>(owner, $"/api/v1/workspaces/{workspace.Slug}");
        (detail.Agents, detail.AgentLimit).ShouldBe((2, 1));
        await ShouldBeProblemAsync(await owner.PostAsJsonAsync("/api/v1/tokens",
            new CreateApiTokenRequest("bot", ApiTokenKind.Agent, "fourth-bot", null, workspace.Slug), Json.Options, Ct),
            HttpStatusCode.Conflict, "agent_cap_reached");
    }

    private async Task<Guid> JoinAsMemberAsync(HttpClient owner, string slug)
    {
        var user = TestUser.New();
        var invited = await ReadAsync<MemberResponse>(await owner.PostAsJsonAsync($"/api/v1/workspaces/{slug}/members",
            new InviteMemberRequest(user.Email, WorkspaceRole.Member), Json.Options, Ct), HttpStatusCode.Created);
        var client = Factory.CreateUserClient(user);
        await ReadAsync<WorkspaceSummary>(await client.PostAsync($"/api/v1/invites/{invited.Id}/accept", null, Ct));
        return invited.Id;
    }
}
