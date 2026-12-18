using Kupro.Api.Auth;
using Kupro.Api.Common;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Workspaces;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Kupro.Api.Tenancy;

/// <summary>Minimum workspace role for an action or controller. Without it, any active member (Guest+) may call.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class WorkspaceRoleAttribute(WorkspaceRole minimum) : Attribute
{
    public WorkspaceRole Minimum { get; } = minimum;
}

/// <summary>
/// Requires billing access (ADR-013): Owners, and people an Owner granted it, whatever their role. Agent tokens never
/// pass, not even an Owner's.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class BillingAccessAttribute : Attribute;

/// <summary>For people only: agent tokens get 403, even an Owner's (imports keep source tokens and create members, ADR-019).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class PeopleOnlyAttribute : Attribute;

/// <summary>
/// Global filter: any route with a <c>{workspace}</c> segment is resolved to a workspace the caller is an active member
/// of, or answered with 404 so other tenants' workspaces are indistinguishable from missing ones.
/// </summary>
public sealed class WorkspaceAccessFilter(WorkspaceService workspaces, WorkspaceContext workspaceContext)
    : IAsyncActionFilter
{
    public const string RouteKey = "workspace";

    /// <summary>Which client sent the request: <c>web</c>, <c>cli</c> or <c>mcp</c>; default <c>api</c>.</summary>
    public const string ClientHeader = "X-Kupro-Client";

    /// <summary>With <c>X-Kupro-Client: voice</c>: what the person said, percent-encoded (task 036).</summary>
    public const string SaidHeader = "X-Kupro-Said";

    /// <summary>As long as a meeting proposal's snippet.</summary>
    public const int SaidMaxLength = 1000;

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (context.RouteData.Values[RouteKey] is not string slug)
        {
            await next();
            return;
        }

        var http = context.HttpContext;
        var userId = http.User.GetUserId();
        var agentName = http.User.GetAgentName();
        var access = await workspaces.ResolveAccessAsync(
            slug, userId, agentName, http.User.GetTokenWorkspaceId(), http.RequestAborted);

        if (access.Outcome == WorkspaceAccessOutcome.NotFound)
        {
            context.Result = Problems.Create(http, StatusCodes.Status404NotFound, "workspace_not_found");
            return;
        }

        if (access.Outcome == WorkspaceAccessOutcome.Deactivated)
        {
            context.Result = Problems.Create(http, StatusCodes.Status403Forbidden, "member_deactivated");
            return;
        }

        var required = context.ActionDescriptor.EndpointMetadata.OfType<WorkspaceRoleAttribute>().LastOrDefault();
        if (required is not null && access.Role < required.Minimum)
        {
            context.Result = Problems.Create(http, StatusCodes.Status403Forbidden, "insufficient_role",
                $"Requires the {required.Minimum} role.");
            return;
        }

        if (agentName is not null && context.ActionDescriptor.EndpointMetadata.OfType<PeopleOnlyAttribute>().Any())
        {
            context.Result = Problems.Create(http, StatusCodes.Status403Forbidden, "people_only", "Agent tokens can't do this. Sign in as a person.");
            return;
        }

        if (!access.CanManageBilling && context.ActionDescriptor.EndpointMetadata.OfType<BillingAccessAttribute>().Any())
        {
            context.Result = Problems.Create(http, StatusCodes.Status403Forbidden, "billing_access_required",
                "Requires billing access. An owner can grant it on the members page.");
            return;
        }

        workspaceContext.Set(access, slug, userId, agentName, AuthExtensions.IsWebSession(http.User));
        // Meeting, import and feedback are the server's own: a client can't make its changes read as theirs.
        if (Enum.TryParse<Surface>(http.Request.Headers[ClientHeader], ignoreCase: true, out var surface)
            && surface is Surface.Api or Surface.Web or Surface.Cli or Surface.Mcp or Surface.Voice)
        {
            workspaceContext.Surface = surface;
        }

        if (workspaceContext.Surface == Surface.Voice && Said(http.Request.Headers[SaidHeader]) is { } said)
        {
            workspaceContext.Said = said;
        }

        await next();
    }

    /// <summary>
    /// Decoded, trimmed and cut to <see cref="SaidMaxLength"/> without splitting a surrogate pair; null when empty.
    /// NUL goes: PostgreSQL text can't hold it.
    /// </summary>
    private static string? Said(string? header)
    {
        var said = string.IsNullOrWhiteSpace(header) ? "" : Uri.UnescapeDataString(header).Replace("\0", "").Trim();
        if (said.Length == 0)
        {
            return null;
        }

        var length = Math.Min(said.Length, SaidMaxLength);
        if (length < said.Length && char.IsHighSurrogate(said[length - 1]))
        {
            length--;
        }

        return said[..length];
    }
}
