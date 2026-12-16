using System.CommandLine;
using System.Globalization;
using System.Net;
using Kupro.Cli.Api.Models;

namespace Kupro.Cli.Commands;

/// <summary>workspace, member, invite.</summary>
internal static class WorkspaceCommands
{
    public static IEnumerable<Command> Build()
    {
        yield return Workspace();
        yield return Member();
        yield return Invite();
    }

    private static Command Workspace()
    {
        var workspace = new Command("workspace", "Workspaces you belong to.");

        workspace.Subcommands.Add(new ApiCommand("list", "List your workspaces.", "listWorkspaces").Handle(async (c, ct) =>
        {
            var list = await c.Api.Api.V1.Workspaces.GetAsync(cancellationToken: ct) ?? [];
            var current = c.Session.Config.EffectiveWorkspace;
            await c.Out.ListAsync(list, ["", "SLUG", "ROLE", "NAME"],
                w => [w.Slug == current ? "*" : "", w.Slug, Cli.Dashed(w.Role.ToString()!), w.Name]);
        }));

        workspace.Subcommands.Add(new ApiCommand("get", "Show the current workspace.", "getWorkspace").Handle(async (c, ct) =>
        {
            var w = await (await c.InWorkspaceAsync(ct)).GetAsync(cancellationToken: ct);
            await c.Out.ItemAsync(w!, ("Name", w!.Name), ("Slug", w.Slug), ("Your role", Cli.Dashed(w.Role.ToString()!)),
                ("Billing access", w.CanManageBilling == true ? "yes" : "no"), ("Seats", w.Seats?.ToString()),
                ("Guests", w.GuestLimit is { } limit ? $"{w.Guests} of {limit}" : w.Guests?.ToString()),
                ("Agents", w.AgentLimit is { } agentLimit ? $"{w.Agents} of {agentLimit}" : w.Agents?.ToString()),
                ("Hours/week", w.HoursPerWeek?.ToString()), ("Time registration", w.TimeRegistration == true ? "on" : "off"),
                ("Voice reports", w.VoiceReports is { } reports ? Cli.Dashed(reports.ToString()) : null));
        }));

        var slug = new Argument<string>("slug") { Description = "URL id: lowercase letters, digits, dashes." };
        var name = new Option<string?>("--name") { Description = "Display name (default: the slug)." };
        workspace.Subcommands.Add(new ApiCommand("create", "Create a workspace; you become its owner.", "createWorkspace") { slug, name }
            .Handle(async (c, ct) =>
            {
                var created = await c.Api.Api.V1.Workspaces.PostAsync(
                    new CreateWorkspaceRequest { Slug = c.Get(slug), Name = c.Get(name) ?? c.Get(slug) }, cancellationToken: ct);
                await c.Out.DoneAsync(created!, $"Created {created!.Slug}. Use it with `kupro workspace use {created.Slug}`.");
            }));

        var hours = new Option<double?>("--hours-per-week") { Description = "Capacity per person per week (delivery plan)." };
        var time = new Option<bool?>("--time-registration") { Description = "Turn time registration on (true) or off (false)." };
        var voiceReports = Cli.EnumOption<VoiceReportSetting>("--voice-reports", "Whether members are offered to send Kupro a failed voice command");
        workspace.Subcommands.Add(new ApiCommand("update", "Rename the workspace, change hours per week, or turn time registration or voice reports on or off.", "updateWorkspace") { name, hours, time, voiceReports }
            .Handle(async (c, ct) =>
            {
                var w = await (await c.InWorkspaceAsync(ct)).PatchAsync(
                    new UpdateWorkspaceRequest
                    {
                        Name = c.Get(name),
                        HoursPerWeek = c.Get(hours),
                        TimeRegistration = c.Get(time),
                        VoiceReports = c.Get(voiceReports),
                    }, cancellationToken: ct);
                await c.Out.DoneAsync(w!, "Workspace updated.");
            }));

        workspace.Subcommands.Add(Export());
        workspace.Subcommands.Add(new ApiCommand("exports", "List recent exports (owners).", "listExports").Handle(async (c, ct) =>
        {
            var list = await (await c.InWorkspaceAsync(ct)).Exports.GetAsync(cancellationToken: ct) ?? [];
            await c.Out.ListAsync(list, ["ID", "STATE", "SIZE", "STARTED", "BY"],
                e => [e.Id.ToString(), Cli.Dashed(e.State.ToString()!), Size(e.Size), e.CreatedAt?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), e.RequestedBy?.Name]);
        }));

        var useSlug = new Argument<string>("slug") { Description = "Workspace slug." };
        workspace.Subcommands.Add(new Command("use", "Make a workspace the default for later commands.") { useSlug }.Handle(async (c, ct) =>
        {
            var w = await c.Api.Api.V1.Workspaces[c.Get(useSlug)].GetAsync(cancellationToken: ct);
            c.Session.Config.Workspace = w!.Slug;
            c.Session.Config.Save();
            await c.Out.MessageAsync($"Now using {w.Name} ({w.Slug}).");
        }));

        return workspace;
    }

    /// <summary>Starts an export (or joins the one building), waits for it, and downloads it with -o (task 016).</summary>
    private static Command Export()
    {
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Save the ZIP to this file." };
        var noWait = new Option<bool>("--no-wait") { Description = "Start it and return; check later with `workspace exports`." };
        return new ApiCommand("export", "Export the whole workspace as a ZIP: JSON, CSV and attachment files (owners).",
            "createExport", "getExport") { output, noWait }.Handle(async (c, ct) =>
        {
            var api = await c.InWorkspaceAsync(ct);
            var export = await api.Exports.PostAsync(cancellationToken: ct);
            while (!c.Get(noWait) && export!.State == ExportState.Building)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
                export = await api.Exports[export.Id!.Value].GetAsync(cancellationToken: ct);
            }

            if (export!.State == ExportState.Failed)
            {
                throw new CliException("The export failed. Try again, or contact support if it keeps failing.");
            }

            if (c.Get(output) is { } target && export.DownloadUrl is { } url)
            {
                using var http = new HttpClient(new SocketsHttpHandler { DefaultProxyCredentials = CredentialCache.DefaultCredentials }); // Storage, not the API: no API auth or transport.
                await using var source = await http.GetStreamAsync(new Uri(url), ct);
                await using var sink = target.Create();
                await source.CopyToAsync(sink, ct);
                await c.Out.DoneAsync(export, $"Saved the export ({Size(export.Size)}) to {target.FullName}.");
                return;
            }

            await c.Out.ItemAsync(export, ("Export", export.Id.ToString()), ("State", Cli.Dashed(export.State.ToString()!)),
                ("Size", Size(export.Size)), ("Download", export.DownloadUrl), ("Deleted", export.ExpiresAt?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        });
    }

    private static string? Size(long? bytes) => bytes switch
    {
        null => null,
        < 1024 * 1024 => $"{Math.Max(1, bytes.Value / 1024)} KB",
        _ => $"{bytes.Value / (1024.0 * 1024):0.0} MB",
    };

    private static Command Member()
    {
        var member = new Command("member", "People and agents in the workspace.");

        member.Subcommands.Add(new ApiCommand("list", "List members, invites, deactivated members and placeholders from imports.", "listMembers").Handle(async (c, ct) =>
        {
            var api = await c.InWorkspaceAsync(ct);
            var members = await api.Members.GetAsync(cancellationToken: ct) ?? [];
            await c.Out.ListAsync(members, ["ID", "KIND", "ROLE", "BILLING", "STATUS", "NAME"],
                m => [m.Id?.ToString(), Cli.Dashed(m.Kind.ToString()!), Cli.Dashed(m.Role.ToString()!), Billing(m), Cli.Dashed(m.Status.ToString()!),
                    m.Kind == MemberKind.Agent ? $"{m.Name} (for {m.OwnerName})" : m.Email is { } e && e != m.Name ? $"{m.Name} <{e}>" : m.Name]);
            if (!c.Out.Json)
            {
                // Agents are included, one per seat on hosted Kupro (ADR-013).
                var w = await api.GetAsync(cancellationToken: ct);
                await c.Out.MessageAsync(w!.AgentLimit is { } limit ? $"agents: {w.Agents} of {limit}" : $"agents: {w.Agents}");
            }
        }));

        var email = new Argument<string>("email") { Description = "Email to invite." };
        var role = Cli.EnumOption<WorkspaceRole>("--role", "Role on joining (default member; guest is free: view and comment)");
        var billing = new Option<bool>("--billing") { Description = "Grant billing access: see usage and cost, manage the subscription." };
        member.Subcommands.Add(new ApiCommand("invite", "Invite someone by email.", "inviteMember") { email, role, billing }.Handle(async (c, ct) =>
        {
            var invited = await (await c.InWorkspaceAsync(ct)).Members.PostAsync(new InviteMemberRequest
            {
                Email = c.Get(email),
                Role = c.Get(role) ?? WorkspaceRole.Member,
                CanManageBilling = c.Get(billing) ? true : null,
            }, cancellationToken: ct);
            await c.Out.DoneAsync(invited!, $"Invited {invited!.Email}.");
        }));

        var id = new Argument<Guid>("member-id") { Description = "Member id (from `member list`)." };
        var newRole = Cli.EnumOption<WorkspaceRole>("--role", "New role");
        var newBilling = new Option<bool?>("--billing") { Description = "Grant (true) or revoke (false) billing access." };
        member.Subcommands.Add(new ApiCommand("update", "Change a member's role or billing access.", "updateMember") { id, newRole, newBilling }
            .Handle(async (c, ct) =>
            {
                if (c.Get(newRole) is null && c.Get(newBilling) is null)
                {
                    throw new CliException("Nothing to change: pass --role, --billing or both.");
                }

                await (await c.InWorkspaceAsync(ct)).Members[c.Get(id)].PatchAsync(
                    new UpdateMemberRequest { Role = c.Get(newRole), CanManageBilling = c.Get(newBilling) }, cancellationToken: ct);
                await c.Out.MessageAsync("Member updated.");
            }));

        member.Subcommands.Add(new ApiCommand("deactivate", "Remove access and revoke their tokens; history keeps their name.",
            "deactivateMember") { id }.Handle(async (c, ct) =>
        {
            await (await c.InWorkspaceAsync(ct)).Members[c.Get(id)].Deactivate.PostAsync(cancellationToken: ct);
            await c.Out.MessageAsync("Member deactivated.");
        }));

        var placeholderEmail = new Option<string?>("--email") { Description = "Where to send the invite (default: the email from the source)." };
        var placeholderRole = Cli.EnumOption<WorkspaceRole>("--role", "Role on joining (default member; guest is free: view and comment)");
        member.Subcommands.Add(new ApiCommand("invite-placeholder", "Invite the person behind a placeholder from an import; their history follows.",
            "invitePlaceholder") { id, placeholderEmail, placeholderRole, billing }.Handle(async (c, ct) =>
        {
            var invited = await (await c.InWorkspaceAsync(ct)).Members[c.Get(id)].Invite.PostAsync(new InvitePlaceholderRequest
            {
                Email = c.Get(placeholderEmail),
                Role = c.Get(placeholderRole) ?? WorkspaceRole.Member,
                CanManageBilling = c.Get(billing) ? true : null,
            }, cancellationToken: ct);
            await c.Out.DoneAsync(invited!, $"Invited {invited!.Name} at {invited.Email}.");
        }));

        var into = new Option<Guid>("--into") { Description = "Member id of the person who gets the history.", Required = true };
        member.Subcommands.Add(new ApiCommand("merge", "Merge a placeholder from an import into a person: every reference moves, the placeholder is deleted.",
            "mergePlaceholder") { id, into }.Handle(async (c, ct) =>
        {
            await (await c.InWorkspaceAsync(ct)).Members[c.Get(id)].Merge.PostAsync(
                new MergePlaceholderRequest { IntoMemberId = c.Get(into) }, cancellationToken: ct);
            await c.Out.MessageAsync("Placeholder merged.");
        }));

        return member;
    }

    /// <summary>Owners have billing access by role; others only when granted.</summary>
    private static string Billing(MemberResponse m) =>
        m.Role == WorkspaceRole.Owner ? "owner" : m.CanManageBilling == true ? "yes" : "";

    private static Command Invite()
    {
        var invite = new Command("invite", "Workspace invites sent to you.");

        invite.Subcommands.Add(new ApiCommand("list", "List your pending invites.", "listInvites").Handle(async (c, ct) =>
        {
            var invites = await c.Api.Api.V1.Invites.GetAsync(cancellationToken: ct) ?? [];
            await c.Out.ListAsync(invites, ["ID", "WORKSPACE", "ROLE", "NAME"],
                i => [i.MemberId?.ToString(), i.WorkspaceSlug, Cli.Dashed(i.Role.ToString()!), i.WorkspaceName]);
        }));

        var id = new Argument<Guid>("id") { Description = "Invite id (from `invite list`)." };
        invite.Subcommands.Add(new ApiCommand("accept", "Accept an invite and join the workspace.", "acceptInvite") { id }.Handle(async (c, ct) =>
        {
            var joined = await c.Api.Api.V1.Invites[c.Get(id)].Accept.PostAsync(cancellationToken: ct);
            await c.Out.DoneAsync(joined!, $"Joined {joined!.Name} ({joined.Slug}).");
        }));

        return invite;
    }
}
