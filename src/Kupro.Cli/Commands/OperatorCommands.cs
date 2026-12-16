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
        command.Subcommands.Add(Hours());
        command.Subcommands.Add(Usage());
        command.Subcommands.Add(Outbox());
        command.Subcommands.Add(VoiceReportCommands.Operator());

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

    private static Command Hours()
    {
        var hours = new Command("hours", "Requests for more AI hours (task 043): who asked, the month's numbers, grant or decline.");
        var status = new Option<HoursRequestStatus?>("--status") { Description = "open, granted or declined." };
        var limit = new Option<int?>("--limit") { Description = "Page size 1-200 (default 50)." };
        var cursor = new Option<string?>("--cursor") { Description = "Next page, from the previous output." };
        hours.Subcommands.Add(new ApiCommand("list", "Open requests oldest first, then decided ones newest first.", "listOperatorHoursRequests") { status, limit, cursor }
            .Handle(async (c, ct) =>
            {
                var page = await c.Api.Api.V1.Operator.HoursRequests.GetAsync(r =>
                {
                    r.QueryParameters.Status = c.Get(status);
                    r.QueryParameters.Limit = c.Get(limit);
                    r.QueryParameters.Cursor = c.Get(cursor);
                }, ct);
                if (c.Out.Json)
                {
                    await c.Out.ItemAsync(page!);
                    return;
                }

                await c.Out.ListAsync(page!.Items ?? [], ["ID", "WORKSPACE", "MONTH", "STATUS", "GRANTS", "USED", "PER SEAT", "RAN OUT", "ASKED BY", "NOTE"],
                    r => [r.Id?.ToString(), r.WorkspaceSlug, r.Period?.ToString(), Cli.Dashed(r.Status.ToString()!),
                        (r.Grants?.Count ?? 0).ToString(CultureInfo.InvariantCulture),
                        string.Create(CultureInfo.InvariantCulture, $"{r.HoursUsed:0.#} of {r.HoursIncluded + r.HoursGranted:0.#} h"),
                        string.Create(CultureInfo.InvariantCulture, $"{(r.Seats > 0 ? r.HoursUsed / r.Seats : 0):0.##} h"),
                        Date(r.RanOutAt), string.Join(", ", (r.Askers ?? []).Select(a => a.Name)),
                        (r.Askers ?? []).Select(a => a.Note).FirstOrDefault(n => n is not null)]);
                await c.Out.MessageAsync(string.Create(CultureInfo.InvariantCulture,
                    $"{page.Open} open. This month's median: {page.MedianHoursPerSeat:0.##} h per seat (of {page.HoursPerSeat:0.#} included)."));
                await MoreAsync(c, page.NextCursor);
            }));

        var id = new Argument<Guid>("id") { Description = "Request id, from `operator hours list`." };
        var add = new Option<int>("--hours") { Description = "Whole hours to add to the request's month, 1-100.", Required = true };
        var note = new Option<string?>("--note") { Description = "A reply sent with the email." };
        var seen = new Option<int>("--grants-seen")
        {
            Description = "GRANTS from `operator hours list`: the grants you saw. A grant since is refused, so running this again can't add the hours twice.",
            Required = true,
        };
        hours.Subcommands.Add(new ApiCommand("grant", "Add hours to the request's month; they end on the 1st. Emails the people who asked and the owners.",
            "grantAiHours") { id, add, note, seen }.Handle(async (c, ct) =>
        {
            var r = await c.Api.Api.V1.Operator.HoursRequests[c.Get(id)].Grant.PostAsync(
                new GrantHoursRequest { Hours = c.Get(add), Note = c.Get(note), GrantsSeen = c.Get(seen) }, cancellationToken: ct);
            await c.Out.DoneAsync(r!, $"Added {c.Get(add)} hours to {r!.WorkspaceName} for the month.");
        }));

        var reply = new Option<string>("--note") { Description = "The reply they read in the email and the app.", Required = true };
        hours.Subcommands.Add(new ApiCommand("decline", "Decline an open request for the month, with a reply.", "declineAiHours") { id, reply }
            .Handle(async (c, ct) =>
            {
                var r = await c.Api.Api.V1.Operator.HoursRequests[c.Get(id)].Decline.PostAsync(
                    new DeclineHoursRequest { Note = c.Get(reply) }, cancellationToken: ct);
                await c.Out.DoneAsync(r!, $"Declined {r!.WorkspaceName}; they get your reply by email.");
            }));

        return hours;
    }

    private static Command Outbox()
    {
        var outbox = new Command("outbox", "Emails Kupro gave up on after a day of retries (ADR-025): retry or delete them. Deleted 30 days after they were written.");
        var failure = Cli.EnumOption<OutboxFailure>("--failure", "Why the last attempt failed");
        var limit = new Option<int?>("--limit") { Description = "Page size 1-200 (default 50)." };
        var cursor = new Option<string?>("--cursor") { Description = "Next page, from the previous output." };
        outbox.Subcommands.Add(new ApiCommand("list", "Given-up messages, newest first, with why they failed.", "listOperatorOutbox") { failure, limit, cursor }
            .Handle(async (c, ct) =>
            {
                var page = await c.Api.Api.V1.Operator.Outbox.GetAsync(r =>
                {
                    r.QueryParameters.Failure = c.Get(failure);
                    r.QueryParameters.Limit = c.Get(limit);
                    r.QueryParameters.Cursor = c.Get(cursor);
                }, ct);
                if (c.Out.Json)
                {
                    await c.Out.ItemAsync(page!);
                    return;
                }

                await c.Out.ListAsync(page!.Items ?? [], ["ID", "KIND", "TO", "SUBJECT", "WHY", "TRIES", "GAVE UP", "DELETED", "ERROR"],
                    m => [m.Id?.ToString(), m.Kind, m.Target, m.Summary, Cli.Dashed(m.Failure.ToString()!),
                        m.Attempts?.ToString(CultureInfo.InvariantCulture), Time(m.DeadAt), Date(m.DeletesAt), m.Error]);
                await c.Out.MessageAsync($"{page.Total} given up, {page.Retrying} still being retried. `operator outbox retry <id>...` sends now.");
                await MoreAsync(c, page.NextCursor);
            }));

        var ids = new Argument<Guid[]>("ids") { Description = "Message ids, from `operator outbox list`; up to 100.", Arity = ArgumentArity.OneOrMore };
        outbox.Subcommands.Add(new ApiCommand("retry", "Send given-up messages now. A sent one is deleted; one that fails again stays.", "retryOutboxMessages") { ids }
            .Handle(async (c, ct) =>
            {
                var r = (await c.Api.Api.V1.Operator.Outbox.Retry.PostAsync(
                    new OutboxIdsRequest { Ids = [.. c.Get(ids)!.Select(i => (Guid?)i)] }, cancellationToken: ct))!;
                var items = r.Items ?? [];
                var failed = items.Where(i => i.Sent != true).ToList();
                await c.Out.DoneAsync(r, $"Sent {items.Count - failed.Count}, failed again {failed.Count}, skipped {r.Skipped}."
                    + string.Concat(failed.Select(f => $"\n  {f.Id}: {f.Error}")));
            }));

        outbox.Subcommands.Add(new ApiCommand("delete", "Delete given-up messages: they are never sent, and nobody is told.", "deleteOutboxMessages") { ids }
            .Handle(async (c, ct) =>
            {
                var r = (await c.Api.Api.V1.Operator.Outbox.DeletePath.PostAsync(
                    new OutboxIdsRequest { Ids = [.. c.Get(ids)!.Select(i => (Guid?)i)] }, cancellationToken: ct))!;
                await c.Out.DoneAsync(r, $"Deleted {r.Deleted}, skipped {r.Skipped}.");
            }));

        return outbox;
    }

    private static Command Usage()
    {
        var months = new Option<int?>("--months") { Description = "Months back, 1-12 (default 6)." };
        var csv = new Option<bool>("--csv") { Description = "One CSV row per workspace and month, for a spreadsheet." };
        return new ApiCommand("usage", "AI hours per workspace and month, with the median and 90th percentile per seat: the numbers for pricing.",
            "getOperatorAiUsage") { months, csv }.Handle(async (c, ct) =>
        {
            var usage = (await c.Api.Api.V1.Operator.AiUsage.GetAsync(r => r.QueryParameters.Months = c.Get(months), ct))!;
            if (c.Out.Json)
            {
                await c.Out.ItemAsync(usage);
                return;
            }

            static string N(double? v) => (v ?? 0).ToString("0.##", CultureInfo.InvariantCulture);
            if (c.Get(csv))
            {
                await c.Out.MessageAsync("month,workspace,seats,hours_included,hours_granted,hours_used,meeting_hours,voice_hours,hours_per_seat,kupro_euro,own_key_hours,reached_80,ran_out,requests");
                foreach (var m in usage.Months ?? [])
                {
                    foreach (var r in m.Rows ?? [])
                    {
                        await c.Out.MessageAsync(string.Join(',', m.Period?.ToString(), r.Slug, r.Seats?.ToString(CultureInfo.InvariantCulture),
                            N(r.HoursIncluded), r.HoursGranted?.ToString(CultureInfo.InvariantCulture), N(r.HoursUsed), N(r.MeetingHours),
                            N(r.VoiceHours), N(r.HoursPerSeat), r.KuproEuro?.ToString("0.00", CultureInfo.InvariantCulture), N(r.OwnKeyHours),
                            Date(r.Reached80At), Date(r.RanOutAt), r.Requests?.ToString(CultureInfo.InvariantCulture)));
                    }
                }

                return;
            }

            foreach (var m in usage.Months ?? [])
            {
                var s = m.Summary!;
                await c.Out.MessageAsync(string.Create(CultureInfo.InvariantCulture,
                    $"{m.Period:yyyy-MM}: {s.Workspaces} workspaces, {s.OnKuproHours} on Kupro's hours. Per seat: median {N(s.MedianHoursPerSeat)} h, 90th percentile {N(s.P90HoursPerSeat)} h (of {N(usage.HoursPerSeat)} included). Ran out: {s.RanOut}{(s.MedianRanOutDay is { } d ? $", median day {d}" : "")}. Kupro paid €{s.KuproEuro:0.00}, €{s.KuproEuroPerSeat:0.00} a seat. Requests {s.Requests}, {s.HoursGranted} h granted."));
                await c.Out.ListAsync(m.Rows ?? [], ["WORKSPACE", "SEATS", "USED", "PER SEAT", "MEETINGS", "VOICE", "GRANTED", "KUPRO €", "OWN KEY", "RAN OUT"],
                    r => [r.Slug, r.Seats?.ToString(CultureInfo.InvariantCulture), $"{N(r.HoursUsed)} h", $"{N(r.HoursPerSeat)} h", $"{N(r.MeetingHours)} h",
                        $"{N(r.VoiceHours)} h", r.HoursGranted is > 0 ? $"+{r.HoursGranted} h" : "", r.KuproEuro?.ToString("0.00", CultureInfo.InvariantCulture),
                        r.OwnKeyHours is > 0 ? $"{N(r.OwnKeyHours)} h" : "", Date(r.RanOutAt)]);
            }
        });
    }

    private static string? Date(DateTimeOffset? at) => at?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? Time(DateTimeOffset? at) => at?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static Task MoreAsync(CommandContext c, string? next) =>
        next is null ? Task.CompletedTask : c.Out.MessageAsync($"More: --cursor {next}");
}
