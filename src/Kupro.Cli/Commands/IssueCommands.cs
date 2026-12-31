using System.CommandLine;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kupro.Cli.Api.Models;
using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Abstractions.Serialization;

namespace Kupro.Cli.Commands;

/// <summary>issue list|search|get|create|create-many|update|update-many|move|close|delete|relate|unrelate.</summary>
internal static class IssueCommands
{
    /// <summary>Value that empties a field in <c>issue update</c>.</summary>
    private const string None = "none";

    /// <summary>Names of <see cref="IssueSummary"/>'s JSON fields, for <c>--fields</c>.</summary>
    private static readonly string[] RowFields =
        ["id", "key", "type", "title", "state", "priority", "assignee", "parentKey", "effort", "startDate", "dueDate", "labels", "rank", "sprintId", "createdAt", "updatedAt", "version"];

    private static readonly JsonSerializerOptions PickedJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static IEnumerable<Command> Build()
    {
        var issue = new Command("issue", "Issues: list, search, read, create, update, move, relate, comment, attach.");
        issue.Subcommands.Add(List(search: false));
        issue.Subcommands.Add(List(search: true));
        issue.Subcommands.Add(Get());
        issue.Subcommands.Add(Diff());
        issue.Subcommands.Add(Version());
        issue.Subcommands.Add(Create());
        issue.Subcommands.Add(CreateMany());
        issue.Subcommands.Add(Update());
        issue.Subcommands.Add(UpdateMany());
        issue.Subcommands.Add(Move());
        issue.Subcommands.Add(Close());
        issue.Subcommands.Add(Delete());
        issue.Subcommands.Add(Relate());
        issue.Subcommands.Add(Unrelate());
        issue.Subcommands.Add(DecisionCommands.Build());
        issue.Subcommands.Add(ReviewCommands.Review());
        foreach (var command in CommentCommands.IssueSubcommands())
        {
            issue.Subcommands.Add(command);
        }

        yield return issue;
    }

    /// <summary><c>issue list [-q query]</c>, or <c>issue search words...</c> (the same operation, query as arguments).</summary>
    private static Command List(bool search)
    {
        var query = new Option<string?>("--query", "-q") { Description = "Search text and filters, e.g. \"drag epics type:feature state:todo assignee:me due:<=2027-01-31 decision:open\"." };
        var words = new Argument<string[]>("query") { Description = "Search text and filters, e.g. drag epics state:todo assignee:me.", Arity = ArgumentArity.OneOrMore };
        var project = new Option<string[]>("--project", "-p") { Description = "Project key; repeat for several.", AllowMultipleArgumentsPerToken = true };
        var state = Cli.EnumListOption<IssueState>("--state", "State");
        var type = Cli.EnumListOption<IssueType>("--type", "Type");
        var assignee = new Option<string?>("--assignee") { Description = "Member id, `me`, or `none`." };
        var label = new Option<string?>("--label") { Description = "Label name." };
        var parent = new Option<string?>("--parent") { Description = "Parent issue key: list its children." };
        var sprint = new Option<string?>("--sprint") { Description = "Sprint id, `active` or `none`." };
        var sort = Cli.EnumOption<IssueSort>("--sort", "Order (default: relevance when searching, else updated)");
        var limit = new Option<int?>("--limit") { Description = "Page size, 1-200 (default 50)." };
        var cursor = new Option<string?>("--cursor") { Description = "Continue from a previous page's nextCursor." };
        var all = new Option<bool>("--all") { Description = "Follow pages until the end." };
        var fields = new Option<string[]>("--fields")
        {
            Description = $"JSON output only: fields to keep per issue, comma-separated ({string.Join(",", RowFields)}).",
            AllowMultipleArgumentsPerToken = true,
        };
        var command = search
            ? new ApiCommand("search", "Search issues: free text (typo tolerant) plus key:value filters.", "listIssues") { words }
            : new ApiCommand("list", "List issues with filters.", "listIssues") { query };
        foreach (var option in new Option[] { project, state, type, assignee, label, parent, sprint, sort, limit, cursor, all, fields })
        {
            command.Options.Add(option);
        }

        return command.Handle(async (c, ct) =>
        {
            var picked = ParseFields(c.Get(fields));
            var issues = (await c.InWorkspaceAsync(ct)).Issues;
            var items = new List<IssueSummary>();
            var next = c.Get(cursor);
            IssuePage? page;
            do
            {
                var pageCursor = next;
                page = await issues.GetAsync(r =>
                {
                    var q = r.QueryParameters;
                    q.Q = search ? string.Join(' ', c.Get(words) ?? []) : c.Get(query);
                    q.Project = c.Get(project) is { Length: > 0 } p ? p : null;
                    q.State = c.Get(state) is { Length: > 0 } s ? s : null;
                    q.Type = c.Get(type) is { Length: > 0 } t ? t : null;
                    q.Assignee = c.Get(assignee);
                    q.Label = c.Get(label);
                    q.Parent = c.Get(parent);
                    q.Sprint = c.Get(sprint);
                    q.Sort = c.Get(sort);
                    q.Limit = c.Get(limit);
                    q.Cursor = pageCursor;
                }, ct);
                items.AddRange(page?.Items ?? []);
                next = page?.NextCursor;
            }
            while (c.Get(all) && next is not null);

            if (c.Out.Json && picked is not null)
            {
                await c.Out.Writer.WriteLineAsync(await PickedJsonAsync(items, picked, c.Get(all) ? null : next), ct);
                return;
            }

            if (c.Out.Json)
            {
                await c.Out.ItemAsync(new IssuePage { Items = items, NextCursor = c.Get(all) ? null : next });
                return;
            }

            await c.Out.ListAsync(items, ["KEY", "STATE", "PRIORITY", "ASSIGNEE", "LABELS", "TITLE"], i =>
                [i.Key, Cli.Dashed(i.State.ToString()!), i.Priority == IssuePriority.None ? "" : Cli.Dashed(i.Priority.ToString()!),
                    i.Assignee?.Name, string.Join(",", i.Labels ?? []),
                    (i.Type == IssueType.Task ? "" : $"[{i.Type}] ") + i.Title]);
            if (next is not null)
            {
                await c.Out.MessageAsync($"More: --cursor {next} (or --all)");
            }
        });
    }

    private static string[]? ParseFields(string[]? values)
    {
        if (values is not { Length: > 0 })
        {
            return null;
        }

        var picked = values.SelectMany(v => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToArray();
        return picked.FirstOrDefault(f => !RowFields.Contains(f)) is { } unknown
            ? throw new CliException($"Unknown field '{unknown}'. Fields: {string.Join(", ", RowFields)}.")
            : picked;
    }

    /// <summary>The page as JSON with only the picked fields on each issue. Same shape as without <c>--fields</c>, so agents parse one format.</summary>
    private static async Task<string> PickedJsonAsync(List<IssueSummary> items, string[] picked, string? next)
    {
        var page = JsonNode.Parse(await KiotaJsonSerializer.SerializeAsStringAsync(new IssuePage { Items = items, NextCursor = next }))!.AsObject();
        foreach (var item in page["items"]!.AsArray())
        {
            var row = item!.AsObject();
            foreach (var field in row.Select(p => p.Key).Where(f => !picked.Contains(f)).ToList())
            {
                row.Remove(field);
            }
        }

        return page.ToJsonString(PickedJson);
    }

    /// <summary>The moved issue as JSON with what waits on it, named as in the MCP answer.</summary>
    private static async Task<string> WithOpenAsync(IssueSummary moved, Waiting open)
    {
        var json = JsonNode.Parse(await KiotaJsonSerializer.SerializeAsStringAsync(moved))!.AsObject();
        if (open.Decisions > 0)
        {
            json["openDecisions"] = open.Decisions;
        }

        if (open.Blocking > 0)
        {
            json["blockingFindings"] = open.Blocking;
        }

        return json.ToJsonString(PickedJson);
    }

    private static Command Get()
    {
        var key = KeyArgument();
        return new ApiCommand("get", "Show an issue with its description, children and relations.", "getIssue") { key }
            .Handle(async (c, ct) =>
            {
                var i = await (await c.InWorkspaceAsync(ct)).Issues[c.Get(key)].GetAsync(cancellationToken: ct);
                await c.Out.ItemAsync(i!,
                    ("Key", i!.Key),
                    ("Title", i.Title),
                    ("Type", Cli.Dashed(i.Type.ToString()!)),
                    ("State", Cli.Dashed(i.State.ToString()!)),
                    ("Priority", Cli.Dashed(i.Priority.ToString()!)),
                    ("Assignee", i.Assignee?.Name),
                    ("Parent", i.Parent is { } p ? $"{p.Key} {p.Title}" : null),
                    ("Effort", i.Effort is { } e ? $"{e}h" + (i.ChildEffort is { } ce ? $" (children {ce}h)" : "") : null),
                    ("Start", i.StartDate?.ToString()),
                    ("Due", i.DueDate?.ToString()),
                    ("Labels", string.Join(", ", i.Labels ?? [])),
                    ("Children", string.Join("\n" + new string(' ', 11), (i.Children ?? []).Select(ch => $"{ch.Key} [{Cli.Dashed(ch.State.ToString()!)}] {ch.Title}"))),
                    ("Relations", string.Join("\n" + new string(' ', 11), (i.Relations ?? []).Select(r => $"{Cli.Dashed(r.Type.ToString()!)} {r.Issue?.Key} {r.Issue?.Title}"))),
                    ("Decisions", string.Join("\n" + new string(' ', 11), (i.Decisions ?? []).Select(d =>
                        $"{d.Number} [{Cli.Dashed(d.State.ToString()!)}] {d.Question}{(d.Outcome is { } outcome ? $" -> {outcome}. {d.Reason}" : "")}"))),
                    ("Review", ReviewCommands.Describe(i)),
                    ("Created by", i.CreatedBy?.Name),
                    ("Version", i.Version?.ToString()),
                    ("Description", i.Description is { } d ? "\n" + d : null));
            });
    }

    private static Command Diff()
    {
        var key = KeyArgument();
        var from = new Option<int>("--from") { Description = "The version to start at.", Required = true };
        var to = new Option<int?>("--to") { Description = "The version to end at. Default: the current one." };
        return new ApiCommand("diff", "Show what changed in an issue's description between two versions.", "diffIssue") { key, from, to }
            .Handle(async (c, ct) =>
            {
                var diff = (await (await c.InWorkspaceAsync(ct)).Issues[c.Get(key)].Diff.GetAsync(r =>
                {
                    r.QueryParameters.From = c.Get(from);
                    r.QueryParameters.To = c.Get(to);
                }, ct))!;
                var text = diff.Diff is { Length: > 0 } changed ? changed.TrimEnd('\n') : $"No difference between version {diff.From} and {diff.To}.";
                await c.Out.DoneAsync(diff, diff.From == c.Get(from) ? text : $"{text}\nVersion {c.Get(from)}'s text wasn't kept: this starts at {diff.From} and leaves out what changed before it.");
            });
    }

    private static Command Version()
    {
        var key = KeyArgument();
        var number = new Argument<int>("number") { Description = "Version number, from `kupro issue get`." };
        return new ApiCommand("version", "Show an issue's description as it was at a version. If its text wasn't kept, the next one that was.", "getIssueVersion") { key, number }
            .Handle(async (c, ct) =>
            {
                var v = (await (await c.InWorkspaceAsync(ct)).Issues[c.Get(key)].Versions[c.Get(number)].GetAsync(cancellationToken: ct))!;
                await c.Out.ItemAsync(v,
                    ("Key", v.Key),
                    ("Version", $"{v.Version} (current: {v.CurrentVersion})"),
                    ("Written by", v.By?.Name),
                    ("Written", v.At?.ToString("u", System.Globalization.CultureInfo.InvariantCulture)),
                    ("Description", v.Description is { } d ? "\n" + d : null));
            });
    }

    private static Command Create()
    {
        var project = new Option<string>("--project", "-p") { Description = "Project key.", Required = true };
        var title = new Option<string>("--title", "-t") { Description = "Title.", Required = true };
        var f = new IssueFieldOptions();
        var command = new ApiCommand("create", "Create an issue.", "createIssue") { project, title };
        f.AddTo(command);

        return command.Handle(async (c, ct) =>
        {
            var request = new CreateIssueRequest
            {
                Project = c.Get(project)!.ToUpperInvariant(),
                Title = c.Get(title),
                Type = c.Get(f.Type),
                Description = await f.DescriptionAsync(c, ct),
                State = c.Get(f.State),
                Priority = c.Get(f.Priority),
                Assignee = c.Get(f.Assignee),
                Parent = c.Get(f.Parent),
                Effort = ParseEffort(c.Get(f.Effort)),
                StartDate = ParseDate(c.Get(f.Start)),
                DueDate = ParseDate(c.Get(f.Due)),
                Labels = c.Get(f.Labels) is { Length: > 0 } l ? [.. l] : null,
                Sprint = c.Get(f.Sprint),
            };
            var created = await (await c.InWorkspaceAsync(ct)).Issues.PostAsync(request, cancellationToken: ct);
            await c.Out.DoneAsync(created!, $"Created {created!.Key}: {created.Title}");
        });
    }

    private static Command CreateMany()
    {
        var file = FileOption("JSON: { \"issues\": [CreateIssueRequest, ...] } (up to 100).");
        return new ApiCommand("create-many", "Create up to 100 issues from JSON, all-or-nothing.", "createIssues") { file }
            .Handle(async (c, ct) =>
            {
                var request = await ReadJsonAsync(c.Get(file)!, CreateIssuesRequest.CreateFromDiscriminatorValue, ct);
                var created = await (await c.InWorkspaceAsync(ct)).Issues.Bulk.PostAsync(request, cancellationToken: ct) ?? [];
                await c.Out.ListAsync(created, ["KEY", "TITLE"], i => [i.Key, i.Title]);
            });
    }

    private static Command Update()
    {
        var key = KeyArgument();
        var title = new Option<string?>("--title", "-t") { Description = "New title." };
        var f = new IssueFieldOptions(forUpdate: true);
        var add = new Option<string[]>("--add-label") { Description = "Add a label; repeatable.", AllowMultipleArgumentsPerToken = true };
        var remove = new Option<string[]>("--remove-label") { Description = "Remove a label; repeatable.", AllowMultipleArgumentsPerToken = true };
        var ifVersion = new Option<int?>("--if-version") { Description = "The version of the description you read. Refuses, with a diff, if it has changed since." };
        var command = new ApiCommand("update", "Update an issue. Pass `none` to empty assignee, parent, effort or dates.", "updateIssue")
            { key, title, add, remove, ifVersion };
        f.AddTo(command);

        return command.Handle(async (c, ct) =>
        {
            var clear = new List<IssueField?>();
            string? Field(Option<string?> option, IssueField field)
            {
                var value = c.Get(option);
                if (value is not null && value.Equals(None, StringComparison.OrdinalIgnoreCase))
                {
                    clear.Add(field);
                    return null;
                }

                return value;
            }

            var description = await f.DescriptionAsync(c, ct);
            var request = new UpdateIssueRequest
            {
                Title = c.Get(title),
                Type = c.Get(f.Type),
                Description = description,
                State = c.Get(f.State),
                Priority = c.Get(f.Priority),
                Assignee = Field(f.Assignee, IssueField.Assignee),
                Parent = Field(f.Parent, IssueField.Parent),
                Effort = ParseEffort(Field(f.Effort, IssueField.Effort)),
                StartDate = ParseDate(Field(f.Start, IssueField.StartDate)),
                DueDate = ParseDate(Field(f.Due, IssueField.DueDate)),
                Labels = c.Get(f.Labels) is { Length: > 0 } l ? [.. l] : null,
                AddLabels = c.Get(add) is { Length: > 0 } a ? [.. a] : null,
                RemoveLabels = c.Get(remove) is { Length: > 0 } r ? [.. r] : null,
                Sprint = Field(f.Sprint, IssueField.Sprint),
                Clear = clear.Count > 0 ? clear : null,
                IfVersion = c.Get(ifVersion),
            };
            var updated = await (await c.InWorkspaceAsync(ct)).Issues[c.Get(key)].PatchAsync(request, cancellationToken: ct);
            var open = request.State == IssueState.InProgress ? OpenNotice(WaitingOn(updated!), updated!.Key) : "";
            await c.Out.DoneAsync(updated!, $"Updated {updated!.Key}.{open}");
        });
    }

    private static Command UpdateMany()
    {
        var file = FileOption("JSON: { \"items\": [{ \"key\": \"KUP-1\", \"changes\": UpdateIssueRequest }, ...] } (up to 100).");
        return new ApiCommand("update-many", "Apply up to 100 updates from JSON, all-or-nothing.", "updateIssues") { file }
            .Handle(async (c, ct) =>
            {
                var request = await ReadJsonAsync(c.Get(file)!, UpdateIssuesRequest.CreateFromDiscriminatorValue, ct);
                var updated = await (await c.InWorkspaceAsync(ct)).Issues.Bulk.PatchAsync(request, cancellationToken: ct) ?? [];
                await c.Out.ListAsync(updated, ["KEY", "STATE", "TITLE"], i => [i.Key, Cli.Dashed(i.State.ToString()!), i.Title]);
            });
    }

    private static Command Move()
    {
        var key = KeyArgument();
        var state = Cli.EnumOption<IssueState>("--state", "Target column");
        var after = new Option<string?>("--after") { Description = "Place directly below this issue." };
        var before = new Option<string?>("--before") { Description = "Place directly above this issue." };
        return new ApiCommand("move", "Move an issue on the board (state and/or position).", "moveIssue") { key, state, after, before }
            .Handle(async (c, ct) =>
            {
                var issue = (await c.InWorkspaceAsync(ct)).Issues[c.Get(key)];
                var moved = await issue.Move.PostAsync(
                    new MoveIssueRequest { State = c.Get(state), After = c.Get(after), Before = c.Get(before) }, cancellationToken: ct);
                var open = c.Get(state) == IssueState.InProgress ? await OpenAfterMoveAsync(moved!.Key!, () => issue.GetAsync(cancellationToken: ct), ct) : default;
                if (c.Out.Json && open != default)
                {
                    await c.Out.Writer.WriteLineAsync((await WithOpenAsync(moved!, open)).AsMemory(), ct);
                    return;
                }

                await c.Out.DoneAsync(moved!, $"Moved {moved!.Key} to {Cli.Dashed(moved.State.ToString()!)}.{OpenNotice(open, moved.Key)}");
            });
    }

    /// <summary>What waits on an issue that has moved. The move is done, so a failure here is only a warning.</summary>
    private static async Task<Waiting> OpenAfterMoveAsync(string key, Func<Task<IssueDetail?>> read, CancellationToken ct)
    {
        try
        {
            return WaitingOn((await read())!);
        }
        catch (Exception e) when (e is ApiException or HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            await (Cli.Runtime.Value?.Error ?? Console.Error).WriteLineAsync(
                $"warning: {key} was moved, but its open decisions and findings couldn't be read. See them with: kupro issue review {key}".AsMemory(), ct);
            return default;
        }
    }

    private static Command Close()
    {
        var key = KeyArgument();
        var canceled = new Option<bool>("--canceled") { Description = "Close as canceled instead of done." };
        return new ApiCommand("close", "Mark an issue done (or canceled).", "updateIssue") { key, canceled }
            .Handle(async (c, ct) =>
            {
                var state = c.Get(canceled) ? IssueState.Canceled : IssueState.Done;
                var closed = await (await c.InWorkspaceAsync(ct)).Issues[c.Get(key)].PatchAsync(
                    new UpdateIssueRequest { State = state }, cancellationToken: ct);
                await c.Out.DoneAsync(closed!, $"Closed {closed!.Key} as {Cli.Dashed(state.ToString())}.");
            });
    }

    private static Command Delete()
    {
        var key = KeyArgument();
        var withSubIssues = new Option<bool>("--with-sub-issues") { Description = "Also delete the issues under it. Required when it has any." };
        var dryRun = new Option<bool>("--dry-run") { Description = "Show what would go and what stops it. Deletes nothing." };
        var yes = new Option<bool>("--yes", "-y") { Description = "Delete without asking." };
        var version = new Option<string?>("--if-version") { Description = "The dry run's version. Refuses if the sub-issues are no longer the ones it counted." };
        return new ApiCommand("delete", "Delete an issue for good, e.g. a typo or a duplicate. Close real work as canceled instead.", "deleteIssue", "getIssueDeletion")
            { key, withSubIssues, dryRun, yes, version }.Handle(async (c, ct) =>
        {
            var issue = (await c.InWorkspaceAsync(ct)).Issues[c.Get(key)];
            var check = (await issue.Deletion.GetAsync(cancellationToken: ct))!;
            var (subIssues, blocked) = (check.SubIssues ?? 0, Blocked(check));
            if (c.Get(dryRun))
            {
                await c.Out.ItemAsync(check, ("Key", check.Key), ("Sub-issues", $"{subIssues}"), ("Comments", $"{check.Comments}"), ("Files", $"{check.Files}"), ("Decisions", $"{check.Decisions}"), ("Reviews", $"{check.Reviews}"),
                    ("Blocked by", blocked), ("Version", check.Version));
                return;
            }

            if (blocked is not null)
            {
                throw new CliException($"{check.Key} can't be deleted: {blocked}. To drop the work and keep its history: `kupro issue close {check.Key} --canceled`.");
            }

            if (subIssues > 0 && !c.Get(withSubIssues))
            {
                throw new CliException($"{check.Key} has {Count(subIssues, "sub-issue")}. Pass --with-sub-issues to delete them too, or move them out first.");
            }

            if (!c.Get(yes))
            {
                var under = subIssues > 0 ? $" and its {Count(subIssues, "sub-issue")}" : "";
                var question = $"Delete {check.Key}{under}, with {Count(check.Comments ?? 0, "comment")}, {Count(check.Files ?? 0, "file")}, {Count(check.Decisions ?? 0, "decision")} and {Count(check.Reviews ?? 0, "review")}? This can't be undone.";
                if (!await c.ConfirmAsync(question, "Pass --yes to delete without being asked.", ct))
                {
                    await c.Out.MessageAsync("Nothing deleted.");
                    return;
                }
            }

            await issue.DeleteAsync(r =>
            {
                r.QueryParameters.WithSubIssues = c.Get(withSubIssues);
                r.QueryParameters.Version = c.Get(version) ?? check.Version;
            }, ct);
            await c.Out.DoneAsync(check, $"Deleted {check.Key}.");
        });
    }

    /// <summary>What to read before starting on an issue: nothing stops the start (ADR-008).</summary>
    private static string OpenNotice(Waiting open, string? key) =>
        (open.Decisions > 0 ? $"\n{Count(open.Decisions, "open decision")}: kupro issue decision list {key}" : "")
        + (open.Blocking > 0 ? $"\n{Count(open.Blocking, "blocking finding")}: kupro issue review {key}" : "");

    private static Waiting WaitingOn(IssueDetail issue) =>
        new((issue.Decisions ?? []).Count(d => d.State == DecisionState.Open), issue.Review?.Blocking ?? 0);

    /// <summary>Decisions no one has made and blocking findings no one has resolved.</summary>
    private readonly record struct Waiting(int Decisions, int Blocking);

    internal static string Count(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";

    private static string? Blocked(IssueDeletionCheck check)
    {
        if (check.Blockers is not { Count: > 0 } blockers)
        {
            return null;
        }

        var reasons = string.Join("; ", blockers.GroupBy(b => b.Kind).Select(g => g.Key switch
        {
            DeletionBlockerKind.Time => "time is or was logged on ",
            DeletionBlockerKind.ClosedSprint => "part of a closed sprint's report: ",
            _ => "created by someone else: ",
        } + string.Join(", ", g.Select(b => b.IssueKey))));
        return check.BlockerCount > blockers.Count ? $"{reasons} ({check.BlockerCount} in all)" : reasons;
    }

    private static Command Relate()
    {
        var key = KeyArgument();
        var type = Cli.EnumArgument<RelationKind>("relation", "How the issue relates to the target");
        var target = new Argument<string>("target") { Description = "The other issue's key." };
        return new ApiCommand("relate", "Relate two issues, e.g. `issue relate KUP-1 blocks KUP-2`.", "addIssueRelation")
            { key, type, target }.Handle(async (c, ct) =>
        {
            var relation = await (await c.InWorkspaceAsync(ct)).Issues[c.Get(key)].Relations.PostAsync(
                new AddRelationRequest { Type = c.Get(type), Target = c.Get(target) }, cancellationToken: ct);
            await c.Out.DoneAsync(relation!, $"{c.Get(key)} {Cli.Dashed(relation!.Type.ToString()!)} {relation.Issue?.Key} (relation {relation.Id}).");
        });
    }

    private static Command Unrelate()
    {
        var key = KeyArgument();
        var id = new Argument<Guid>("relation-id") { Description = "Relation id (from `issue get --json`)." };
        return new ApiCommand("unrelate", "Remove a relation.", "removeIssueRelation") { key, id }.Handle(async (c, ct) =>
        {
            await (await c.InWorkspaceAsync(ct)).Issues[c.Get(key)].Relations[c.Get(id)].DeleteAsync(cancellationToken: ct);
            await c.Out.MessageAsync("Relation removed.");
        });
    }

    internal static Argument<string> KeyArgument() => new("key") { Description = "Issue key, e.g. KUP-12." };

    internal static Option<string> FileOption(string description) =>
        new("--file", "-f") { Description = $"Path, or - for stdin. {description}", Required = true };

    internal static async Task<T> ReadJsonAsync<T>(string path, ParsableFactory<T> factory, CancellationToken ct) where T : IParsable
    {
        var json = path == "-" ? await Console.In.ReadToEndAsync(ct) : await File.ReadAllTextAsync(path, ct);
        try
        {
            return await KiotaJsonSerializer.DeserializeAsync(json, factory, ct)
                ?? throw new CliException("The JSON file is empty.");
        }
        catch (System.Text.Json.JsonException e)
        {
            throw new CliException($"The file isn't valid JSON: {e.Message}");
        }
    }

    private static double? ParseEffort(string? value) =>
        value is null ? null
        : double.TryParse(value.TrimEnd('h', 'H'), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var hours) ? hours
        : throw new CliException($"Effort '{value}' isn't a number of hours.");

    private static Date? ParseDate(string? value) =>
        value is null ? null
        : DateOnly.TryParseExact(value, "yyyy-MM-dd", out var date) ? new Date(date.Year, date.Month, date.Day)
        : throw new CliException($"Date '{value}' isn't YYYY-MM-DD.");

    /// <summary>Options shared by create and update.</summary>
    private sealed class IssueFieldOptions(bool forUpdate = false)
    {
        private readonly string _clearHint = forUpdate ? " `none` empties it." : "";

        public Option<IssueType?> Type { get; } = Cli.EnumOption<IssueType>("--type", "Type");
        public Option<IssueState?> State { get; } = Cli.EnumOption<IssueState>("--state", "State");
        public Option<IssuePriority?> Priority { get; } = Cli.EnumOption<IssuePriority>("--priority", "Priority");
        public Option<string?> Description { get; } = new("--description", "-d") { Description = "Markdown description." };
        public Option<string?> DescriptionFile { get; } = new("--description-file") { Description = "Read the description from a file, or - for stdin." };
        public Option<string?> Assignee { get; } = new("--assignee", "-a") { Description = "Member id of a person, or `me`. Agents can't be assignees." };
        public Option<string?> Parent { get; } = new("--parent") { Description = "Parent issue key." };
        public Option<string?> Effort { get; } = new("--effort", "-e") { Description = "Estimate in hours, e.g. 6 or 1.5." };
        public Option<string?> Start { get; } = new("--start") { Description = "Start date, YYYY-MM-DD." };
        public Option<string?> Due { get; } = new("--due") { Description = "Due date, YYYY-MM-DD." };
        public Option<string?> Sprint { get; } = new("--sprint") { Description = "Sprint id or `active`." };
        public Option<string[]> Labels { get; } = new("--label", "-l") { Description = "Label; repeatable.", AllowMultipleArgumentsPerToken = true };

        public void AddTo(Command command)
        {
            foreach (var option in new[] { Assignee, Parent, Effort, Start, Due, Sprint })
            {
                option.Description += _clearHint;
            }

            if (forUpdate)
            {
                Labels.Description = "Replace all labels; repeatable.";
            }

            command.Options.Add(Type);
            command.Options.Add(State);
            command.Options.Add(Priority);
            command.Options.Add(Description);
            command.Options.Add(DescriptionFile);
            command.Options.Add(Assignee);
            command.Options.Add(Parent);
            command.Options.Add(Effort);
            command.Options.Add(Start);
            command.Options.Add(Due);
            command.Options.Add(Labels);
            command.Options.Add(Sprint);
        }

        public async Task<string?> DescriptionAsync(CommandContext c, CancellationToken ct) =>
            c.Get(DescriptionFile) is { } path
                ? path == "-" ? await Console.In.ReadToEndAsync(ct) : await File.ReadAllTextAsync(path, ct)
                : c.Get(Description);
    }
}
