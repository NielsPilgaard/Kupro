using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Kupro.Import.Snapshot;

namespace Kupro.Import.Kupro;

/// <summary>
/// A Kupro export ZIP (task 016, format 1) as a source: moves a workspace, or a self-hosted one, into another (task
/// 023). Keys, people, sprints, milestones, comments, attachments and field history come across through the same
/// pipeline as any source. <c>workspace.json</c> is streamed to disk table by table (<see cref="ExportSpool"/>), so
/// memory doesn't grow with the workspace.
/// </summary>
public sealed class KuproExportConnector : ISourceConnector, IDisposable
{
    private const int Format = 1;

    /// <summary>The default for <c>Imports:MaxExportJsonMegabytes</c>: guards the disk against a ZIP bomb.</summary>
    public const int DefaultMaxJsonMegabytes = 1024;

    /// <summary>The tables this connector reads; the rest of <c>workspace.json</c> is skipped.</summary>
    private static readonly string[] Tables =
        ["users", "members", "projects", "labels", "issues", "issueVersions", "decisions", "earlierOutcomes", "issueRelations", "sprints", "milestones", "projectCapacity", "reviews", "comments", "activity", "attachments"];

    /// <summary>Kupro's states, with categories that map each back onto itself.</summary>
    private static readonly SourceStatus[] States =
    [
        new() { Id = "backlog", Name = "Backlog", Category = "backlog" },
        new() { Id = "todo", Name = "Todo", Category = "todo" },
        new() { Id = "inProgress", Name = "In Progress", Category = "inprogress" },
        new() { Id = "inReview", Name = "In Review", Category = "inprogress" },
        new() { Id = "done", Name = "Done", Category = "done" },
        new() { Id = "canceled", Name = "Canceled", Category = "done" },
    ];

    private readonly ZipArchive _zip;
    private readonly ExportSpool _spool;

    private KuproExportConnector(ZipArchive zip, ExportSpool spool) => (_zip, _spool) = (zip, spool);

    /// <summary>Opens the export. The stream must be seekable and stay open while the connector is used.</summary>
    public static Task<KuproExportConnector> OpenAsync(Stream zip, CancellationToken ct) => OpenAsync(zip, DefaultMaxJsonMegabytes, ct);

    /// <inheritdoc cref="OpenAsync(Stream, CancellationToken)"/>
    public static async Task<KuproExportConnector> OpenAsync(Stream zip, int maxJsonMegabytes, CancellationToken ct)
    {
        var maxBytes = (long)Math.Max(1, maxJsonMegabytes) << 20;
        var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        try
        {
            var entry = archive.GetEntry("workspace.json") ?? throw new SnapshotFormatException("This is not a Kupro export: it has no workspace.json.");
            if (entry.Length > maxBytes)
            {
                throw ExportSpool.TooLarge(maxBytes);
            }

            ExportSpool spool;
            await using (var stream = await entry.OpenAsync(ct))
            {
                spool = await ExportSpool.SplitAsync(stream, Tables, maxBytes, ct);
            }

            if (spool.Format != Format)
            {
                spool.Dispose();
                throw new SnapshotFormatException($"Kupro can read export format {Format}; this export has another.");
            }

            return new KuproExportConnector(archive, spool);
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _spool.Dispose();
        _zip.Dispose();
    }

    public Task<SourceDescription> DescribeAsync(CancellationToken ct) => Task.FromResult(new SourceDescription
    {
        Source = new SnapshotSource { Kind = SourceKinds.Kupro },
        Projects = [.. Rows("projects").Select(p => new SourceProject
        {
            Id = Str(p, "id")!,
            Key = Str(p, "key"),
            Name = Str(p, "name") ?? Str(p, "key")!,
            Capacity = Capacity(Str(p, "id")!),
            Budget = Num(p, "budgetHours") is { } hours ? new SourceBudget { Hours = hours, From = Day(Str(p, "budgetFrom")), To = Day(Str(p, "budgetTo")) } : null,
        })],
        People = People(),
        ItemTypes =
        [
            new SourceItemType { Id = "epic", Name = "Epic", Level = 2 },
            new SourceItemType { Id = "feature", Name = "Feature", Level = 1 },
            new SourceItemType { Id = "task", Name = "Task", Level = 0 },
        ],
        Statuses = States,
    });

    public async IAsyncEnumerable<ISnapshotRecord> ReadAsync(ReadScope scope, string? cursor, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        var projects = scope.Projects.Count == 0 ? null : new HashSet<string>(scope.Projects, StringComparer.Ordinal);
        foreach (var person in People())
        {
            yield return person;
        }

        foreach (var sprint in Rows("sprints").Where(s => projects is null || projects.Contains(Str(s, "projectId")!)))
        {
            yield return new SourceSprint
            {
                Id = Str(sprint, "id")!,
                Name = Str(sprint, "name")!,
                Project = Str(sprint, "projectId"),
                Start = Day(Str(sprint, "startDate")),
                End = Day(Str(sprint, "endDate")),
                Closed = Str(sprint, "state") == "closed",
            };
        }

        foreach (var milestone in Rows("milestones").Where(m => projects is null || projects.Contains(Str(m, "projectId")!)))
        {
            yield return new SourceVersion { Id = Str(milestone, "id")!, Project = Str(milestone, "projectId")!, Name = Str(milestone, "name")!, Date = Day(Str(milestone, "date")) };
        }

        var labels = Rows("labels").ToDictionary(l => Str(l, "id")!, l => Str(l, "name")!, StringComparer.Ordinal);
        var items = new HashSet<string>(StringComparer.Ordinal);
        var descriptions = new Dictionary<string, SourceDescriptionVersion>(StringComparer.Ordinal);
        // In board order: the commit ranks items in the order it reads them. Sorted by offset, not held in memory.
        var ranked = _spool.RowsWithOffsets("issues")
            .Where(r => projects is null || projects.Contains(Str(r.Row, "projectId")!))
            .Select(r => (Rank: Num(r.Row, "rank"), r.Offset))
            .OrderBy(r => r.Rank)
            .Select(r => r.Offset);
        foreach (var issue in _spool.RowsAt("issues", ranked))
        {
            ct.ThrowIfCancellationRequested();
            var id = Str(issue, "id")!;
            items.Add(id);
            var created = Time(Str(issue, "createdAt"))!.Value;
            if (Num(issue, "descriptionVersion") is > 1 and <= int.MaxValue and var version)
            {
                descriptions[id] = new SourceDescriptionVersion
                {
                    Item = id,
                    Number = (int)version,
                    Current = true,
                    Author = Str(issue, "descriptionById"),
                    Created = Time(Str(issue, "descriptionAt")),
                };
            }

            yield return new SourceItem
            {
                Id = id,
                Key = Str(issue, "key"),
                Project = Str(issue, "projectId")!,
                Type = Str(issue, "type") ?? "task",
                Status = Str(issue, "state") ?? "todo",
                Title = Str(issue, "title") ?? "",
                Description = Str(issue, "description"),
                DescriptionMarkup = MarkupKind.Markdown,
                Parent = Str(issue, "parentId"),
                Assignee = Str(issue, "assigneeId"),
                Creator = Str(issue, "createdById"),
                Priority = Str(issue, "priority"),
                Labels = issue.TryGetProperty("labels", out var own) && own.ValueKind == JsonValueKind.Array
                    ? [.. own.EnumerateArray().Select(l => labels.GetValueOrDefault(Str(l, "labelId")!)).OfType<string>()]
                    : [],
                EstimateSeconds = Num(issue, "effort") is { } hours ? (long)Math.Round(hours * 3600) : null,
                Start = Day(Str(issue, "startDate")),
                Due = Day(Str(issue, "dueDate")),
                Sprint = Str(issue, "sprintId"),
                Created = created,
                Updated = Time(Str(issue, "updatedAt")) ?? created,
                Resolved = Time(Str(issue, "completedAt")),
            };
        }

        // An issue's old texts, then its current version. The export has them in issue order.
        string? describing = null;
        foreach (var version in Rows("issueVersions").Where(v => descriptions.ContainsKey(Str(v, "issueId")!) && Num(v, "number") is >= 1 and <= int.MaxValue))
        {
            var item = Str(version, "issueId")!;
            if (describing is not null && describing != item && descriptions.Remove(describing, out var current))
            {
                yield return current;
            }

            describing = item;
            yield return new SourceDescriptionVersion
            {
                Item = item,
                Number = (int)Num(version, "number")!.Value,
                Author = Str(version, "writtenById"),
                Body = Str(version, "body"),
                Markup = MarkupKind.Markdown,
                Created = Time(Str(version, "writtenAt")),
            };
        }

        // The last one, and those whose old texts were all dropped.
        foreach (var current in descriptions.Values.OrderByDescending(d => d.Item == describing))
        {
            yield return current;
        }

        foreach (var decision in Decisions(items))
        {
            yield return decision;
        }

        foreach (var relation in Rows("issueRelations").Where(r => items.Contains(Str(r, "sourceId")!) && items.Contains(Str(r, "targetId")!)))
        {
            yield return new SourceRelation
            {
                From = Str(relation, "sourceId")!,
                To = Str(relation, "targetId")!,
                Kind = Str(relation, "type") switch
                {
                    "blocks" => RelationKinds.Blocks,
                    "duplicates" => RelationKinds.Duplicates,
                    _ => RelationKinds.Relates,
                },
            };
        }

        var decisionNumbers = Rows("decisions").ToDictionary(d => Str(d, "id")!, d => (int)Num(d, "number")!.Value, StringComparer.Ordinal);
        // Before the comments: a finding needs its review.
        foreach (var review in Rows("reviews").Where(r => items.Contains(Str(r, "issueId")!)))
        {
            yield return new SourceComment
            {
                Id = Str(review, "id")!,
                Item = Str(review, "issueId")!,
                Author = Str(review, "authorId"),
                Body = Str(review, "summary") ?? "",
                Markup = MarkupKind.Markdown,
                Created = Time(Str(review, "createdAt"))!.Value,
                ReviewedVersion = (int?)Num(review, "version"),
            };
        }

        foreach (var comment in Rows("comments").Where(c => items.Contains(Str(c, "issueId")!)))
        {
            yield return new SourceComment
            {
                Id = Str(comment, "id")!,
                Item = Str(comment, "issueId")!,
                Author = Str(comment, "authorId"),
                Body = Str(comment, "body") ?? "",
                Markup = MarkupKind.Markdown,
                Created = Time(Str(comment, "createdAt"))!.Value,
                Updated = Time(Str(comment, "editedAt")),
                Review = Str(comment, "reviewId"),
                Finding = !comment.TryGetProperty("blocking", out var blocking) || blocking.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ? null : new SourceFinding
                {
                    Blocking = blocking.GetBoolean(),
                    Quote = Str(comment, "quote"),
                    Decision = Str(comment, "decisionId") is { } about && decisionNumbers.TryGetValue(about, out var number) ? number : null,
                    Code = CodeOf(comment),
                    Resolved = Time(Str(comment, "resolvedAt")),
                    ResolvedBy = Str(comment, "resolvedById"),
                    Reply = Str(comment, "resolvedReply"),
                },
            };
        }

        // An Owner-only file (a feedback report's unmasked screenshot, task 047) stays in the export: the import has no
        // way to keep it Owner-only, so it doesn't come across. Nothing in the issue points at it.
        foreach (var attachment in Rows("attachments").Where(a => Str(a, "issueId") is { } issue && items.Contains(issue)
            && !(a.TryGetProperty("ownerOnly", out var ownerOnly) && ownerOnly.ValueKind == JsonValueKind.True)))
        {
            var id = Str(attachment, "id")!;
            yield return new SourceAttachment
            {
                Id = id,
                Item = Str(attachment, "issueId")!,
                FileName = Str(attachment, "fileName") ?? "attachment",
                ContentType = Str(attachment, "contentType"),
                Size = Num(attachment, "size") is { } size ? (long)size : null,
                Author = Str(attachment, "uploadedById"),
                Created = Time(Str(attachment, "createdAt"))!.Value,

                // Markdown in the export points at files as attachment:ID; the import points that at the copy.
                Url = $"attachment:{id}",
            };
        }

        foreach (var entry in Rows("activity").Where(a => Str(a, "kind") == "updated" && items.Contains(Str(a, "issueId")!)))
        {
            foreach (var change in Changes(entry))
            {
                yield return change;
            }
        }

        yield return new ReadCursor(null);
    }

    /// <summary>The file of an export's attachment: <c>attachments/&lt;issue&gt;/&lt;id&gt;-&lt;name&gt;</c>.</summary>
    public async Task<Stream> FetchAttachmentAsync(SourceAttachment attachment, CancellationToken ct)
    {
        var entry = _zip.Entries.FirstOrDefault(e => e.FullName.StartsWith("attachments/", StringComparison.Ordinal)
                && e.Name.StartsWith(attachment.Id + "-", StringComparison.Ordinal))
            ?? throw new SourceAccessException($"The export has no file for attachment {attachment.FileName}.");
        // Streamed, not buffered: the caller copies it to disk.
        return await entry.OpenAsync(ct);
    }

    /// <summary>Members as people: a person by their name and email, a placeholder or an agent by the name it shows.</summary>
    private List<SourcePerson> People()
    {
        var users = Rows("users").ToDictionary(u => Str(u, "id")!, StringComparer.Ordinal);
        return
        [
            .. Rows("members").Select(m =>
            {
                var user = Str(m, "userId") is { } userId && users.TryGetValue(userId, out var found) ? found : (JsonElement?)null;
                var name = Str(m, "displayName") ?? (user is { } u ? Str(u, "displayName") : null) ?? Str(m, "agentName") ?? "Unknown";
                var email = (user is { } v ? Str(v, "email") : null) ?? Str(m, "placeholderEmail") ?? Str(m, "inviteEmail");
                return new SourcePerson { Id = Str(m, "id")!, Name = name, Email = email };
            }),
        ];
    }

    /// <summary>The decisions on the issues being read. The export has them in issue order.</summary>
    private IEnumerable<SourceDecision> Decisions(HashSet<string> items)
    {
        var numbers = Rows("decisions").ToDictionary(
            d => Str(d, "id")!, d => new SourceDecisionRef { Item = Str(d, "issueId")!, Number = (int)Num(d, "number")!.Value }, StringComparer.Ordinal);
        var earlier = Rows("earlierOutcomes").ToLookup(o => Str(o, "decisionId")!, o => new SourceDecisionOutcome
        {
            Option = Str(o, "option"),
            Text = Str(o, "text") ?? "",
            Reason = Str(o, "reason") ?? "",
            Author = Str(o, "decidedById"),
            Created = Time(Str(o, "decidedAt"))!.Value,
            ReopenedBy = Str(o, "reopenedById"),
            Reopened = Time(Str(o, "reopenedAt")),
        }, StringComparer.Ordinal);

        foreach (var decision in Rows("decisions").Where(d => items.Contains(Str(d, "issueId")!)))
        {
            var id = Str(decision, "id")!;
            yield return new SourceDecision
            {
                Item = numbers[id].Item,
                Number = numbers[id].Number,
                Question = Str(decision, "question") ?? "",
                WhyItMatters = Str(decision, "whyItMatters") ?? "",
                Options = [.. List(decision, "options").Select(o => new SourceDecisionOption
                {
                    Title = Str(o, "title") ?? "", Gives = Str(o, "gives") ?? "", Costs = Str(o, "costs") ?? "",
                })],
                ProposedOption = Str(decision, "proposedOption") ?? "",
                ProposalReason = Str(decision, "proposalReason") ?? "",
                RevisitIf = Str(decision, "revisitIf"),
                Code = CodeOf(decision),
                Replaces = Str(decision, "replacesId") is { } replaced ? numbers.GetValueOrDefault(replaced) : null,
                Author = Str(decision, "createdById"),
                Created = Time(Str(decision, "createdAt"))!.Value,
                Outcome = Time(Str(decision, "decidedAt")) is not { } at ? null : new SourceDecisionOutcome
                {
                    Option = Str(decision, "outcomeOption"),
                    Text = Str(decision, "outcomeText") ?? "",
                    Reason = Str(decision, "outcomeReason") ?? "",
                    Author = Str(decision, "decidedById"),
                    Created = at,
                },
                Earlier = [.. earlier[id]],
            };
        }
    }

    /// <summary>The code references on a decision or a finding.</summary>
    private static List<SourceCodeReference> CodeOf(JsonElement row) =>
        [.. List(row, "code").Select(c => new SourceCodeReference
        {
            Repo = Str(c, "repo") ?? "", Commit = Str(c, "commit") ?? "", Path = Str(c, "path") ?? "", Lines = Str(c, "lines"),
        })];

    private static JsonElement.ArrayEnumerator List(JsonElement row, string name) =>
        row.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : default;

    /// <summary>One <c>updated</c> entry's field changes, in the names a snapshot uses.</summary>
    private static IEnumerable<SourceChange> Changes(JsonElement entry)
    {
        if (Str(entry, "data") is not { } data)
        {
            yield break;
        }

        using var doc = JsonDocument.Parse(data);
        var actor = Str(entry, "actorId");
        var at = Time(Str(entry, "createdAt"))!.Value;
        var id = Str(entry, "id")!;
        foreach (var field in doc.RootElement.EnumerateObject().Where(f => f.Value.ValueKind == JsonValueKind.Object))
        {
            var name = field.Name switch
            {
                "state" => "status",
                "startDate" => "start",
                "dueDate" => "due",
                "effort" => "estimateSeconds",
                _ => field.Name,
            };
            string? Side(string side) =>
                field.Value.TryGetProperty(side, out var v) && v.ValueKind != JsonValueKind.Null
                    ? field.Name == "effort" && v.ValueKind == JsonValueKind.Number ? ((long)Math.Round(v.GetDecimal() * 3600)).ToString(CultureInfo.InvariantCulture)
                    : v.ValueKind == JsonValueKind.Array ? string.Join(", ", v.EnumerateArray().Select(x => x.ToString()))
                    : v.ToString()
                    : null;
            yield return new SourceChange { Id = $"{id}/{field.Name}", Item = Str(entry, "issueId")!, Actor = actor, At = at, Field = name, From = Side("from"), To = Side("to") };
        }
    }

    /// <summary>A project's headcount steps for the delivery plan, or none.</summary>
    private List<SourceCapacity>? Capacity(string projectId)
    {
        List<SourceCapacity> steps =
        [
            .. Rows("projectCapacity")
                .Where(c => Str(c, "projectId") == projectId && Str(c, "fromMonth") is not null && Num(c, "people") is not null)
                .Select(c => new SourceCapacity { From = DateOnly.Parse(Str(c, "fromMonth")!, CultureInfo.InvariantCulture), People = Num(c, "people")!.Value }),
        ];
        return steps.Count == 0 ? null : steps;
    }

    private IEnumerable<JsonElement> Rows(string table) => _spool.Rows(table);

    private static string? Str(JsonElement row, string property) =>
        row.TryGetProperty(property, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : null;

    private static decimal? Num(JsonElement row, string property) =>
        row.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDecimal() : null;

    private static DateTimeOffset? Time(string? text) =>
        text is not null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    private static DateOnly? Day(string? text) =>
        text is not null && DateOnly.TryParse(text.Length >= 10 ? text[..10] : text, CultureInfo.InvariantCulture, out var day) ? day : null;
}
