using System.CommandLine;
using System.Globalization;
using Kupro.Cli.Api.Models;

namespace Kupro.Cli.Commands;

/// <summary>
/// beta (your place in the private beta) and operator (Kupro staff: workspaces, waitlist, invites; task 040). Operator
/// commands need a `kupro login` session with the kupro-operator role: API tokens never pass.
/// </summary>
internal static class OperatorCommands
{
    public static IEnumerable<Command> Build()
    {
        yield return Beta();
        yield return Operator();
    }

    private static Command Beta()
    {
        var beta = new Command("beta", "Your place in Kupro's private beta: the waitlist and your invite.");

        beta.Subcommands.Add(new ApiCommand("status", "Whether you may create a workspace, and whether you're on the waitlist.", "getBetaStatus")
            .Handle(async (c, ct) => await StatusAsync(c, (await c.Api.Api.V1.Beta.GetAsync(cancellationToken: ct))!)));

        var language = new Option<string?>("--language", "-l") { Description = "Language for our emails: en or da (default en)." };
        language.AcceptOnlyFromAmong("en", "da");
        beta.Subcommands.Add(new ApiCommand("join", "Join the waitlist with your account email; we invite teams by batch.", "joinWaitlistSignedIn") { language }
            .Handle(async (c, ct) =>
            {
                var status = await c.Api.Api.V1.Beta.Waitlist.PostAsync(new JoinWaitlistSignedInRequest
                {
                    Language = c.Get(language) ?? "en",
                    ConsentText = "kupro beta join: Kupro may keep my email to invite me to the beta. I can remove it from any email you send.",
                }, cancellationToken: ct);
                await StatusAsync(c, status!);
            }));

        var link = new Argument<string>("link") { Description = "The invite link from the email, or just its token." };
        beta.Subcommands.Add(new ApiCommand("accept", "Accept a beta invite, so you can create a workspace.", "claimBetaInvite") { link }
            .Handle(async (c, ct) =>
            {
                var status = await c.Api.Api.V1.Beta.Invites.Claim.PostAsync(
                    new WaitlistLinkRequest { Token = Token(c.Get(link)!) }, cancellationToken: ct);
                await StatusAsync(c, status!);
            }));

        return beta;
    }

    private static Task StatusAsync(CommandContext c, BetaStatus s) =>
        c.Out.DoneAsync(s, s.CanCreateWorkspace == true
            ? "You can create a workspace: `kupro workspace create <slug>`."
            : s.OnWaitlist != true ? "Kupro is in private beta. Join the waitlist with `kupro beta join`; we invite teams by batch."
            : s.WaitlistConfirmed == true ? "You're on the waitlist. We'll email you an invite when there's a place."
            : "Check your inbox: click the link we sent to confirm your place on the waitlist.");

    /// <summary>The token from a pasted invite link, or the argument itself.</summary>
    internal static string Token(string link)
    {
        var at = link.IndexOf("token=", StringComparison.Ordinal);
        return at < 0 ? link.Trim() : Uri.UnescapeDataString(link[(at + "token=".Length)..].Split('&', '#')[0].Trim());
    }

    private static Command Operator()
    {
        var command = new Command("operator", "Kupro staff only: every workspace's counts, the waitlist and beta invites. Needs `kupro login`.");
        command.Subcommands.Add(Workspaces());
        command.Subcommands.Add(Waitlist());
        command.Subcommands.Add(Invites());

        var limit = new Option<int?>("--limit") { Description = "Page size 1-200 (default 50)." };
        var cursor = new Option<string?>("--cursor") { Description = "Next page, from the previous output." };
        command.Subcommands.Add(new ApiCommand("log", "Every operator action, newest first.", "listOperatorActions") { limit, cursor }
            .Handle(async (c, ct) =>
            {
                var page = await c.Api.Api.V1.Operator.Actions.GetAsync(r =>
                {
                    r.QueryParameters.Limit = c.Get(limit);
                    r.QueryParameters.Cursor = c.Get(cursor);
                }, ct);
                if (c.Out.Json)
                {
                    await c.Out.ItemAsync(page!);
                    return;
                }

                await c.Out.ListAsync(page!.Items ?? [], ["WHEN", "WHO", "WHAT", "EMAIL", "NOTE"],
                    a => [Time(a.At), a.Operator, Cli.Dashed(a.Kind.ToString()!), a.Email ?? a.WorkspaceSlug, a.Note]);
                await MoreAsync(c, page.NextCursor);
            }));

        return command;
    }

    private static Command Workspaces()
    {
        var workspaces = new Command("workspace", "Every hosted workspace: owners, seats, guests, agents, AI spend. No content.");
        var search = new Option<string?>("--search", "-s") { Description = "Name, slug or owner email contains this." };
        var limit = new Option<int?>("--limit") { Description = "Page size 1-200 (default 50)." };
        var cursor = new Option<string?>("--cursor") { Description = "Next page, from the previous output." };
        workspaces.Subcommands.Add(new ApiCommand("list", "List workspaces, newest first.", "listOperatorWorkspaces") { search, limit, cursor }
            .Handle(async (c, ct) =>
            {
                var page = await c.Api.Api.V1.Operator.Workspaces.GetAsync(r =>
                {
                    r.QueryParameters.Q = c.Get(search);
                    r.QueryParameters.Limit = c.Get(limit);
                    r.QueryParameters.Cursor = c.Get(cursor);
                }, ct);
                if (c.Out.Json)
                {
                    await c.Out.ItemAsync(page!);
                    return;
                }

                await c.Out.ListAsync(page!.Items ?? [], ["SLUG", "SEATS", "GUESTS", "AGENTS", "AI €", "BETA SINCE", "OWNERS"],
                    w => [w.Slug, w.Seats?.ToString(CultureInfo.InvariantCulture), w.Guests?.ToString(CultureInfo.InvariantCulture),
                        Agents(w), Ai(w), Date(w.BetaSince), string.Join(", ", w.Owners ?? [])]);
                await MoreAsync(c, page.NextCursor);
            }));

        var slug = new Argument<string>("slug") { Description = "Workspace slug." };
        workspaces.Subcommands.Add(new ApiCommand("show", "One workspace's counts, its beta invite and the operator actions on it.", "getOperatorWorkspace") { slug }
            .Handle(async (c, ct) =>
            {
                var d = (await c.Api.Api.V1.Operator.Workspaces[c.Get(slug)].GetAsync(cancellationToken: ct))!;
                var w = d.Workspace!;
                await c.Out.ItemAsync(d, ("Name", w.Name), ("Slug", w.Slug), ("Created", Date(w.CreatedAt)),
                    ("Owners", string.Join(", ", w.Owners ?? [])), ("Seats", w.Seats?.ToString(CultureInfo.InvariantCulture)),
                    ("Guests", w.Guests?.ToString(CultureInfo.InvariantCulture)), ("Agents", Agents(w)),
                    ("AI this month", Ai(w)), ("Last activity", Date(w.LastActivity)),
                    ("Beta since", w.BetaSince is null ? "before the beta" : Date(w.BetaSince)),
                    ("Invite", d.Invite is { } i ? $"{i.Email}, sent {Date(i.SentAt)} by {i.InvitedBy}{(i.Note is null ? "" : $" ({i.Note})")}" : null),
                    ("Actions", d.Actions is { Count: > 0 } a ? a.Count.ToString(CultureInfo.InvariantCulture) : null));
            }));

        return workspaces;
    }

    private static Command Waitlist()
    {
        var waitlist = new Command("waitlist", "The private beta's waitlist.");
        var status = Cli.EnumOption<WaitlistStatus>("--status", "Where they are in line");
        var team = Cli.EnumOption<TeamSize>("--team-size", "How many would use Kupro");
        var tool = Cli.EnumOption<CurrentTool>("--tool", "The tracker they use today");
        var agents = Cli.EnumOption<AiAgentUse>("--agents", "Whether they use AI coding agents");
        var language = new Option<string?>("--language", "-l") { Description = "en or da." };
        language.AcceptOnlyFromAmong("en", "da");
        var search = new Option<string?>("--search", "-s") { Description = "Email contains this." };
        var limit = new Option<int?>("--limit") { Description = "Page size 1-200 (default 50)." };
        var cursor = new Option<string?>("--cursor") { Description = "Next page, from the previous output." };
        waitlist.Subcommands.Add(new ApiCommand("list", "List the waitlist, oldest first. Invite with `operator invite send <entry-id>...`.",
            "listOperatorWaitlist") { status, team, tool, agents, language, search, limit, cursor }.Handle(async (c, ct) =>
        {
            var page = await c.Api.Api.V1.Operator.Waitlist.GetAsync(r =>
            {
                var q = r.QueryParameters;
                q.Status = c.Get(status);
                q.TeamSize = c.Get(team);
                q.CurrentTool = c.Get(tool);
                q.AiAgents = c.Get(agents);
                q.Language = c.Get(language);
                q.Q = c.Get(search);
                q.Limit = c.Get(limit);
                q.Cursor = c.Get(cursor);
            }, ct);
            if (c.Out.Json)
            {
                await c.Out.ItemAsync(page!);
                return;
            }

            var n = page!.Counts!;
            await c.Out.MessageAsync($"{n.Waiting} waiting, {n.Unconfirmed} not confirmed, {n.Invited} invited, {n.Accepted} in the beta.");
            await c.Out.ListAsync(page.Items ?? [], ["ENTRY", "STATUS", "LANG", "TEAM", "TOOL", "AGENTS", "JOINED", "EMAIL"],
                e => [e.EntryId?.ToString(), Cli.Dashed(e.Status.ToString()!), e.Language, Enum(e.TeamSize), Enum(e.CurrentTool),
                    Enum(e.AiAgents), Date(e.JoinedAt), e.SwitchReason is { Length: > 0 } why ? $"{e.Email}: {why}" : e.Email]);
            await MoreAsync(c, page.NextCursor);
        }));

        return waitlist;
    }

    private static Command Invites()
    {
        var invites = new Command("invite", "Beta invites: a single-use link to create a workspace, valid 30 days.");

        var status = Cli.EnumOption<BetaInviteStatus>("--status", "Invite status");
        var search = new Option<string?>("--search", "-s") { Description = "Email contains this." };
        var limit = new Option<int?>("--limit") { Description = "Page size 1-200 (default 50)." };
        var cursor = new Option<string?>("--cursor") { Description = "Next page, from the previous output." };
        invites.Subcommands.Add(new ApiCommand("list", "List invites, newest first.", "listOperatorInvites") { status, search, limit, cursor }
            .Handle(async (c, ct) =>
            {
                var page = await c.Api.Api.V1.Operator.Invites.GetAsync(r =>
                {
                    r.QueryParameters.Status = c.Get(status);
                    r.QueryParameters.Q = c.Get(search);
                    r.QueryParameters.Limit = c.Get(limit);
                    r.QueryParameters.Cursor = c.Get(cursor);
                }, ct);
                if (c.Out.Json)
                {
                    await c.Out.ItemAsync(page!);
                    return;
                }

                await c.Out.ListAsync(page!.Items ?? [], ["ID", "STATUS", "SENT", "EXPIRES", "BY", "WORKSPACE", "EMAIL"],
                    i => [i.Id?.ToString(), Cli.Dashed(i.Status.ToString()!), Date(i.SentAt), Date(i.ExpiresAt), i.InvitedBy,
                        i.WorkspaceSlug, i.Note is null ? i.Email : $"{i.Email} ({i.Note})"]);
                await MoreAsync(c, page.NextCursor);
            }));

        var entries = new Argument<Guid[]>("entry-id") { Description = "Waitlist entry ids (from `operator waitlist list`).", Arity = ArgumentArity.ZeroOrMore };
        var email = new Option<string?>("--email") { Description = "Invite this address instead, on the waitlist or not." };
        var language = new Option<string?>("--language", "-l") { Description = "Email language for --email: en or da (entries use their own)." };
        language.AcceptOnlyFromAmong("en", "da");
        var note = new Option<string?>("--note") { Description = "For the log, e.g. \"Batch 4: Jira teams\"." };
        invites.Subcommands.Add(new ApiCommand("send", "Invite waitlist entries, or one email with --email. Emails real people.", "createBetaInvites")
            { entries, email, language, note }.Handle(async (c, ct) =>
        {
            var ids = c.Get(entries) ?? [];
            if ((ids.Length > 0) == (c.Get(email) is not null))
            {
                throw new CliException("Give waitlist entry ids or --email, not both.");
            }

            var sent = (await c.Api.Api.V1.Operator.Invites.PostAsync(new CreateBetaInvitesRequest
            {
                EntryIds = ids.Length > 0 ? [.. ids.Cast<Guid?>()] : null,
                Email = c.Get(email),
                Language = c.Get(language),
                Note = c.Get(note),
            }, cancellationToken: ct))!;
            var count = sent.Sent?.Count ?? 0;
            await c.Out.DoneAsync(sent, $"Sent {count} invite{(count == 1 ? "" : "s")}" +
                (sent.Skipped is > 0 ? $"; skipped {sent.Skipped} (not confirmed, already invited, or not found)." : "."));
        }));

        var id = new Argument<Guid>("invite-id") { Description = "Invite id (from `operator invite list`)." };
        invites.Subcommands.Add(new ApiCommand("resend", "Send an unopened invite again: a new link for 30 days, the old one stops working.",
            "resendBetaInvite") { id }.Handle(async (c, ct) =>
        {
            var invite = await c.Api.Api.V1.Operator.Invites[c.Get(id)].Resend.PostAsync(cancellationToken: ct);
            await c.Out.DoneAsync(invite!, $"Sent a new link to {invite!.Email}; the old one no longer works.");
        }));

        invites.Subcommands.Add(new ApiCommand("void", "Void an invite no workspace was created with.", "voidBetaInvite") { id }
            .Handle(async (c, ct) =>
            {
                await c.Api.Api.V1.Operator.Invites[c.Get(id)].DeleteAsync(cancellationToken: ct);
                await c.Out.MessageAsync("Invite voided.");
            }));

        return invites;
    }

    private static string Agents(OperatorWorkspace w) =>
        w.AgentLimit is { } limit ? $"{w.Agents} of {limit}" : w.Agents?.ToString(CultureInfo.InvariantCulture) ?? "";

    private static string Ai(OperatorWorkspace w) =>
        w.OwnAiKey == true ? "own key" : (w.AiSpendEuro ?? 0).ToString("0.00", CultureInfo.InvariantCulture);

    private static string? Enum<T>(T? value) where T : struct, System.Enum => value is { } v ? Cli.Dashed(v.ToString()) : null;

    private static string? Date(DateTimeOffset? at) => at?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? Time(DateTimeOffset? at) => at?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static Task MoreAsync(CommandContext c, string? next) =>
        next is null ? Task.CompletedTask : c.Out.MessageAsync($"More: --cursor {next}");
}
