using System.ComponentModel;
using Kupro.Api.Common;
using Kupro.Api.Features.Beta;
using Kupro.Api.Features.Operators;
using Kupro.Api.Features.Outbox;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Kupro.Api.Mcp;

/// <summary>
/// The operator backoffice for Kupro's staff (task 040), read-only: one tool to keep the list small (ADR-001). Sending,
/// re-sending and voiding invites, and retrying or deleting given-up emails, are left out on purpose: they decide what
/// real people get.
/// </summary>
public sealed partial class KuproTools
{
    [McpServerTool(Name = McpSetup.OperatorTool, ReadOnly = true), Description(
        "Kupro staff only (the kupro-operator role, signed in; never an API token). Counts and metadata, no workspace " +
        "content. Actions: workspaces (search?) | workspace (slug): counts, its beta invite and operator actions | " +
        "waitlist (status?, teamSize?, currentTool?, aiAgents?, language?, search?) | invites (inviteStatus?, search?) | " +
        "log | hours (hoursStatus?): requests for more AI hours with each month's numbers | usage (months?): AI hours " +
        "per workspace and month with the median and 90th percentile per seat, for pricing | outbox (failure?): emails " +
        "Kupro gave up on after a day of retries, with why | voiceReports: how many wait for review, and days left. " +
        "Granting and declining hours, retrying or deleting emails, and what people said in voice reports are not here. Lists page with limit and cursor (nextCursor).")]
    [CoversOperations("listOperatorWorkspaces", "getOperatorWorkspace", "listOperatorWaitlist", "listOperatorInvites", "listOperatorActions",
        "listOperatorHoursRequests", "getOperatorAiUsage", "listOperatorOutbox", "getOperatorVoiceReportSummary")]
    public async Task<object> Operator(
        [Description("workspaces, workspace, waitlist, invites, log, hours, usage, outbox or voiceReports.")] string action,
        [Description("workspace: its slug.")] string? slug = null,
        [Description("workspaces, waitlist, invites: text the name, slug or email contains.")] string? search = null,
        [Description("waitlist: unconfirmed, waiting, invited or accepted.")] WaitlistStatus? status = null,
        [Description("waitlist: one, twoToFive, sixToTwenty or twentyOnePlus.")] TeamSize? teamSize = null,
        [Description("waitlist: jira, azureDevOps, linear, gitHubIssues, trello, other or none.")] CurrentTool? currentTool = null,
        [Description("waitlist: yes, sometimes or no.")] AiAgentUse? aiAgents = null,
        [Description("waitlist: en or da.")] string? language = null,
        [Description("invites: pending, expired, accepted, used or voided.")] BetaInviteStatus? inviteStatus = null,
        [Description("hours: open, granted or declined.")] HoursRequestStatus? hoursStatus = null,
        [Description("usage: months back, 1-12, default 6.")] int? months = null,
        [Description("outbox: unavailable, rejected, unreadable or other.")] OutboxFailure? failure = null,
        [Description("Page size 1-200, default 50.")] int? limit = null,
        [Description("nextCursor from the previous call.")] string? cursor = null,
        CancellationToken ct = default)
    {
        if (!scope.IsOperator)
        {
            throw new McpException("operator_only: This tool is for Kupro's staff, signed in with the kupro-operator role.");
        }

        return action switch
        {
            "workspaces" => await operators.ListWorkspacesAsync(search, limit, cursor, ct),
            "workspace" => await operators.GetWorkspaceAsync(slug ?? throw new McpException("slug_required: Pass the workspace slug."), ct)
                           ?? throw new McpException($"workspace_not_found: No workspace '{slug}'."),
            "waitlist" => await operators.ListWaitlistAsync(
                new WaitlistQuery(status, teamSize, currentTool, aiAgents, language, search), limit, cursor, ct),
            "invites" => await operators.ListInvitesAsync(inviteStatus, search, limit, cursor, ct),
            "log" => await operators.ListActionsAsync(limit, cursor, ct, voiceReports: false),
            "hours" => await operatorHours.ListAsync(hoursStatus, limit, cursor, ct),
            "usage" => await operatorHours.UsageAsync(months ?? 6, ct),
            "outbox" => await outbox.ListDeadAsync(failure, limit, cursor, ct),
            "voiceReports" => await voiceReports.SummaryAsync(ct),
            _ => throw new McpException($"unknown_action: {action}. Use workspaces, workspace, waitlist, invites, log, hours, usage, outbox or voiceReports."),
        };
    }
}
