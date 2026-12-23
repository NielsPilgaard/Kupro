using System.CommandLine;
using System.Globalization;
using Kupro.Cli.Api.Models;
using Microsoft.Kiota.Abstractions;

namespace Kupro.Cli.Commands;

/// <summary>
/// feedback keys list|create|update|revoke (task 047): the publishable keys a site's feedback widget sends reports
/// with. feedback notifications list|add|remove|resend (task 079): who is emailed about a site's reports. Owners only. The reports themselves are issues labelled <c>feedback</c>: read them with <c>issue list</c>.
/// </summary>
internal static class FeedbackCommands
{
    public static IEnumerable<Command> Build()
    {
        var feedback = new Command("feedback", "The feedback widget: screenshot bug reports from a site land as issues labelled feedback.");
        var keys = new Command("keys", "The publishable keys a site's widget sends reports with. Owners only.");
        foreach (var command in new[] { List(), Create(), Update(), Revoke() })
        {
            keys.Subcommands.Add(command);
        }

        feedback.Subcommands.Add(keys);
        var notifications = new Command("notifications", "Who is emailed about a site's new reports. Each address confirms first. Owners only.");
        foreach (var command in new[] { Notifications(), AddNotification(), RemoveNotification(), ResendNotification() })
        {
            notifications.Subcommands.Add(command);
        }

        feedback.Subcommands.Add(notifications);
        yield return feedback;
    }

    private static Command List() =>
        new ApiCommand("list", "Keys, active first, with their project and sites.", "listFeedbackKeys").Handle(async (c, ct) =>
        {
            var keys = (await (await c.InWorkspaceAsync(ct)).Feedback.Keys.GetAsync(cancellationToken: ct))!;
            await c.Out.ListAsync(keys, ["ID", "NAME", "KEY", "PROJECT", "SITES", "BUTTON", "EMAILS", "NOTIFY", "LAST USED", "STATUS"], k =>
            [
                k.Id?.ToString(), k.Name, k.Key, k.Project, string.Join(", ", k.Origins ?? []), Button(k.Appearance),
                k.StatusEmails == true ? "on" : "off", Notify(k), Date(k.LastUsedAt) ?? "never", k.RevokedAt is { } revoked ? $"revoked {Date(revoked)}" : "active",
            ]);
        });

    private static Command Create()
    {
        var name = new Option<string>("--name") { Description = "What the key is for, e.g. the site's name.", Required = true };
        var project = new Option<string>("--project", "-p") { Description = "Project key the reports are filed in.", Required = true };
        var origins = Origins(required: true);
        var (trigger, position, text, accent) = Appearance();
        var emails = StatusEmails();
        var notify = NotifyOption();
        var notifyAt = NotifyAtOption();
        return new ApiCommand("create", "Create a key for a site. It is publishable: it goes in the page's source. New reports are emailed to you.",
            "createFeedbackKey") { name, project, origins, trigger, position, text, accent, emails, notify, notifyAt }.Handle(async (c, ct) =>
            {
                var key = await (await c.InWorkspaceAsync(ct)).Feedback.Keys.PostAsync(new CreateFeedbackKeyRequest
                {
                    Name = c.Get(name),
                    Project = c.Get(project),
                    Origins = [.. c.Get(origins)!],
                    Trigger = c.Get(trigger),
                    Position = c.Get(position),
                    ButtonText = c.Get(text),
                    Accent = c.Get(accent),
                    StatusEmails = c.Get(emails),
                    Notify = c.Get(notify) ?? FeedbackNotify.Each,
                    NotifyAtUtc = At(c.Get(notifyAt)),
                }, cancellationToken: ct);
                await c.Out.DoneAsync(key!, $"Created {key!.Key} for {string.Join(", ", key.Origins ?? [])}. Reports become {key.Project} issues labelled feedback.");
            });
    }

    private static Command Update()
    {
        var id = new Argument<Guid>("id") { Description = "Key id, from `feedback keys list`." };
        var name = new Option<string?>("--name") { Description = "New name." };
        var origins = Origins(required: false);
        var (trigger, position, text, accent) = Appearance();
        var emails = StatusEmails();
        var notify = NotifyOption();
        var notifyAt = NotifyAtOption();
        return new ApiCommand("update", "Change a key's name, sites, button or emails. Empty --button-text or --accent goes back to the widget's own.",
            "updateFeedbackKey") { id, name, origins, trigger, position, text, accent, emails, notify, notifyAt }.Handle(async (c, ct) =>
            {
                var key = await (await c.InWorkspaceAsync(ct)).Feedback.Keys[c.Get(id)].PatchAsync(new UpdateFeedbackKeyRequest
                {
                    Name = c.Get(name),
                    Origins = c.Get(origins) is { Length: > 0 } sites ? [.. sites] : null,
                    Trigger = c.Get(trigger),
                    Position = c.Get(position),
                    ButtonText = c.Get(text),
                    Accent = c.Get(accent),
                    StatusEmails = c.Get(emails),
                    Notify = c.Get(notify),
                    NotifyAtUtc = At(c.Get(notifyAt)),
                }, cancellationToken: ct);
                await c.Out.DoneAsync(key!, $"Updated {key!.Name}.");
            });
    }

    private static Command Revoke()
    {
        var id = new Argument<Guid>("id") { Description = "Key id, from `feedback keys list`." };
        return new ApiCommand("revoke", "Revoke a key: it takes no more reports, at once. The issues it filed stay.", "revokeFeedbackKey") { id }
            .Handle(async (c, ct) =>
            {
                await (await c.InWorkspaceAsync(ct)).Feedback.Keys[c.Get(id)].DeleteAsync(cancellationToken: ct);
                await c.Out.MessageAsync("Revoked: the key takes no more reports.");
            });
    }

    private static Command Notifications()
    {
        var site = SiteOption();
        return new ApiCommand("list", "The addresses emailed about a site's reports, and whether each has confirmed.", "listFeedbackNotifications")
            { site }.Handle(async (c, ct) =>
            {
                var targets = (await (await c.InWorkspaceAsync(ct)).Feedback.Keys[c.Get(site)].Notifications.GetAsync(cancellationToken: ct))!;
                await c.Out.ListAsync(targets, ["ID", "ADDRESS", "STATE", "ADDED"], t =>
                    [t.Id?.ToString(), t.Address, Cli.Dashed(t.State?.ToString() ?? ""), Date(t.CreatedAt)]);
            });
    }

    private static Command AddNotification()
    {
        var site = SiteOption();
        var address = new Argument<string>("address") { Description = "The email address to add." };
        return new ApiCommand("add", "Email an address about a site's reports. It gets one email asking to confirm; nothing more until it does.",
            "addFeedbackNotification") { site, address }.Handle(async (c, ct) =>
            {
                var target = await (await c.InWorkspaceAsync(ct)).Feedback.Keys[c.Get(site)].Notifications
                    .PostAsync(new AddFeedbackNotifyTargetRequest { Address = c.Get(address) }, cancellationToken: ct);
                await c.Out.DoneAsync(target!, target!.State switch
                {
                    FeedbackNotifyState.Confirmed => $"Added {target.Address}: confirmed, it gets the next report.",
                    FeedbackNotifyState.Stopped => $"Added {target.Address}, which stopped these emails before: it gets none"
                        + (target.CanResend == true ? $" unless you ask again with `feedback notifications resend {target.Id}` and it confirms." : "."),
                    _ => $"Added {target.Address}: it gets no reports until it confirms by email.",
                });
            });
    }

    private static Command RemoveNotification()
    {
        var site = SiteOption();
        var target = TargetArgument();
        return new ApiCommand("remove", "Stop emailing an address about a site's reports.", "removeFeedbackNotification") { site, target }
            .Handle(async (c, ct) =>
            {
                await (await c.InWorkspaceAsync(ct)).Feedback.Keys[c.Get(site)].Notifications[c.Get(target)].DeleteAsync(cancellationToken: ct);
                await c.Out.MessageAsync("Removed: the address gets no more emails about this site.");
            });
    }

    private static Command ResendNotification()
    {
        var site = SiteOption();
        var target = TargetArgument();
        return new ApiCommand("resend", "Send the confirmation email again: once a day, three times in all. Also asks an address that stopped.",
            "resendFeedbackNotification") { site, target }.Handle(async (c, ct) =>
            {
                var sent = await (await c.InWorkspaceAsync(ct)).Feedback.Keys[c.Get(site)].Notifications[c.Get(target)].Resend
                    .PostAsync(cancellationToken: ct);
                await c.Out.DoneAsync(sent!, $"Sent {sent!.Address} the confirmation email again.");
            });
    }

    private static Option<Guid> SiteOption() => new("--site")
    {
        Description = "Key id of the site, from `feedback keys list`.",
        Required = true,
    };

    private static Argument<Guid> TargetArgument() => new("id") { Description = "Address id, from `feedback notifications list`." };

    private static Option<FeedbackNotify?> NotifyOption() =>
        Cli.EnumOption<FeedbackNotify>("--notify", "How often new reports are emailed: each, daily (see --notify-at) or off");

    private static Option<TimeOnly?> NotifyAtOption() => new("--notify-at")
    {
        Description = "When the daily email goes out, in UTC, e.g. 07:00 (new keys: 07:00).",
    };

    private static Time? At(TimeOnly? time) => time is { } at ? new Time(at.Hour, at.Minute, at.Second) : null;

    private static string Notify(FeedbackKeyResponse key) => key.Notify == FeedbackNotify.Off
        ? "off"
        : $"{key.Notified ?? 0} address(es){(key.NotifyWaiting is > 0 ? $", {key.NotifyWaiting} waiting" : "")}{(key.Notify == FeedbackNotify.Daily ? $", daily {key.NotifyAtUtc?.ToString()?[..5]} UTC" : "")}";

    private static Option<string[]> Origins(bool required) => new("--origin")
    {
        Description = "A site the widget may send from: example.com (https) or an origin such as http://localhost:5173. Repeat for several"
                      + (required ? "." : "; replaces them all."),
        Required = required,
        AllowMultipleArgumentsPerToken = true,
    };

    private static (Option<FeedbackTrigger?>, Option<FeedbackPosition?>, Option<string?>, Option<string?>) Appearance() =>
    (
        Cli.EnumOption<FeedbackTrigger>("--trigger", "floating: the widget's own button; none: your page opens it"),
        Cli.EnumOption<FeedbackPosition>("--position", "Where the floating button sits"),
        new Option<string?>("--button-text") { Description = "The floating button's text." },
        new Option<string?>("--accent") { Description = "The button's colour, #rrggbb." }
    );

    private static Option<bool?> StatusEmails() => new("--status-emails")
    {
        Description = "Email reporters when their issue moves, once they confirmed their address (true or false; new keys: true).",
    };

    private static string Button(FeedbackAppearance? appearance) => appearance?.Trigger == FeedbackTrigger.None
        ? "none"
        : $"{Cli.Dashed(appearance?.Position?.ToString() ?? "BottomRight")}{(appearance?.ButtonText is { } text ? $" \"{text}\"" : "")}";

    private static string? Date(DateTimeOffset? at) => at?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
