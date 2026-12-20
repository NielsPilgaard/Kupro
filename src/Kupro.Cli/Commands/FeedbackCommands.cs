using System.CommandLine;
using System.Globalization;
using Kupro.Cli.Api.Models;

namespace Kupro.Cli.Commands;

/// <summary>
/// feedback keys list|create|update|revoke (task 047): the publishable keys a site's feedback widget sends reports
/// with. Owners only. The reports themselves are issues labelled <c>feedback</c>: read them with <c>issue list</c>.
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
        yield return feedback;
    }

    private static Command List() =>
        new ApiCommand("list", "Keys, active first, with their project and sites.", "listFeedbackKeys").Handle(async (c, ct) =>
        {
            var keys = (await (await c.InWorkspaceAsync(ct)).Feedback.Keys.GetAsync(cancellationToken: ct))!;
            await c.Out.ListAsync(keys, ["ID", "NAME", "KEY", "PROJECT", "SITES", "BUTTON", "EMAILS", "LAST USED", "STATUS"], k =>
            [
                k.Id?.ToString(), k.Name, k.Key, k.Project, string.Join(", ", k.Origins ?? []), Button(k.Appearance),
                k.StatusEmails == true ? "on" : "off", Date(k.LastUsedAt) ?? "never", k.RevokedAt is { } revoked ? $"revoked {Date(revoked)}" : "active",
            ]);
        });

    private static Command Create()
    {
        var name = new Option<string>("--name") { Description = "What the key is for, e.g. the site's name.", Required = true };
        var project = new Option<string>("--project", "-p") { Description = "Project key the reports are filed in.", Required = true };
        var origins = Origins(required: true);
        var (trigger, position, text, accent) = Appearance();
        var emails = StatusEmails();
        return new ApiCommand("create", "Create a key for a site. It is publishable: it goes in the page's source.", "createFeedbackKey")
            { name, project, origins, trigger, position, text, accent, emails }.Handle(async (c, ct) =>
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
        return new ApiCommand("update", "Change a key's name, sites, button or emails. Empty --button-text or --accent goes back to the widget's own.",
            "updateFeedbackKey") { id, name, origins, trigger, position, text, accent, emails }.Handle(async (c, ct) =>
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
