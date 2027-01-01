using System.CommandLine;
using System.Globalization;
using System.Net;
using Kupro.Cli.Api.Models;
using Kupro.Import;
using Kupro.Import.AzureDevOps;
using Kupro.Import.GitHub;
using Kupro.Import.Jira;
using Kupro.Import.Linear;
using Kupro.Import.Monday;
using Kupro.Import.Trello;
using Kupro.Import.YouTrack;
using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Abstractions.Serialization;
using ReadScope = Kupro.Import.Snapshot.ReadScope;
using SnapshotDescription = Kupro.Import.Snapshot.SourceDescription;
using SourceKinds = Kupro.Import.Snapshot.SourceKinds;

namespace Kupro.Cli.Commands;

/// <summary>
/// kupro import ... (task 023, ADR-019): every step of an import except the interactive People step, which is a mapping
/// file here (<c>import mapping</c> prints the proposed one). Source tokens come from stdin or KUPRO_IMPORT_TOKEN, never
/// an argument, so they stay out of shell history.
/// </summary>
internal static class ImportCommands
{
    private const string TokenVariable = "KUPRO_IMPORT_TOKEN";

    public static IEnumerable<Command> Build()
    {
        var import = new Command("import", "Bring issues over from another tracker, a CSV, a snapshot or a Kupro export (owners).");
        foreach (var command in new[]
                 {
                     FromFile("csv", "csv", "Import a CSV file: prints the columns Kupro found and how it maps them."),
                     FromFile("snapshot", "snapshot", "Import a snapshot ZIP (docs/import-format.md), e.g. from a connector's --local mode."),
                     FromFile("kupro", "kupro", "Move a workspace here from a Kupro export ZIP."),
                     FromSource(SourceKinds.Jira, "Jira Cloud or Data Center", "--url: the site (https://acme.atlassian.net) or server address. Token: email:api-token on Cloud, a personal access token on Data Center."),
                     FromSource(SourceKinds.AzureDevOps, "Azure DevOps Services or Server", "--url: the organisation or collection address. Token: a personal access token with Work Items (Read)."),
                     FromSource(SourceKinds.GitHub, "GitHub Issues", "--url: only for GitHub Enterprise Server. Token: a fine-grained token with Issues and Metadata (read)."),
                     FromSource(SourceKinds.YouTrack, "YouTrack Cloud or self-hosted", "--url: the address you open (https://acme.youtrack.cloud). Token: a permanent token."),
                     FromSource(SourceKinds.Monday, "Monday", "Token: a personal API token."),
                     FromSource(SourceKinds.Linear, "Linear", "Token: a personal API key."),
                     FromSource(SourceKinds.Trello, "Trello", "Token: open the link from `kupro import trello-authorize` and copy the token Trello shows."),
                     Create(), List(), Show(), Upload(), Source(), Csv(), Mapping(), Plan(), Run(), Runs(), Report(), Sync(), Token(), TrelloAuthorize(), Conflicts(), Undo(), Finish(), Delete(),
                 })
        {
            import.Subcommands.Add(command);
        }

        yield return import;
    }

    private static Argument<Guid> Id() => new("id") { Description = "Import id (see `import list`)." };

    private static Command FromFile(string name, string kind, string description)
    {
        var file = new Argument<FileInfo>("file") { Description = "The file to import." };
        return new ApiCommand(name, description, "createImport", "uploadImportSource") { file }.Handle(async (c, ct) =>
        {
            var api = await c.InWorkspaceAsync(ct);
            var created = await api.Imports.PostAsync(new CreateImportRequest { SourceKind = kind }, cancellationToken: ct);
            var upload = await UploadAsync(c, created!.Id!.Value, c.Get(file)!, ct);
            await Uploaded(c, created.Id.Value, upload);
        });
    }

    /// <summary>
    /// <c>kupro import jira --url ...</c>: without --local, the same as <c>import create</c>. With --local the connector
    /// runs here (a server behind a VPN, or a token that must not leave this machine) and uploads a snapshot ZIP with
    /// the attachment bytes in it, so the token never reaches Kupro (ADR-019 Source access).
    /// </summary>
    private static Command FromSource(string kind, string name, string access)
    {
        var url = new Option<string?>("--url") { Description = "The source's address." };
        var key = new Option<string?>("--key") { Description = "With --local: your own Trello API key, if the token is for it. Left out, Kupro's key, the one `kupro import trello-authorize` gives a token for." };
        var local = new Option<bool>("--local") { Description = "Read the source from this machine and upload a snapshot. The token stays here." };
        var projects = new Option<string[]>("--project") { Description = "With --local: a project key or ID to read (repeat it); all projects if left out.", AllowMultipleArgumentsPerToken = true };
        var into = new Option<Guid?>("--import") { Description = "With --local: upload to this import (a re-run) instead of creating one." };
        var board = new Option<string?>("--board") { Description = "With --local: a GitHub project (v2), by title or ID, whose Status, Iteration and estimate refine the issues. Give it again on every re-run." };
        var columns = new Option<string[]>("--column")
        {
            Description = "With --local: which Monday column fills a role on a board, as board:role=column (by title or ID; repeat it). "
                + "Roles: status, people, timeline, date, estimate, points; leave the column out for none. Give them again on every re-run.",
        };
        var output = new Option<FileInfo?>("--out") { Description = "With --local: write the snapshot ZIP here and stop, to look at it before `kupro import snapshot`." };
        var command = new ApiCommand(kind, $"Import from {name}. The token comes from stdin or {TokenVariable}. {access}", "createImport", "uploadImportSource")
        {
            local, projects, into, output,
        };
        if (kind is not (SourceKinds.Linear or SourceKinds.Monday))
        {
            command.Options.Add(url);
        }

        if (kind == SourceKinds.Trello)
        {
            command.Options.Add(key);
        }

        if (kind == SourceKinds.GitHub)
        {
            command.Options.Add(board);
        }

        if (kind == SourceKinds.Monday)
        {
            command.Options.Add(columns);
        }

        return command.Handle(async (c, ct) =>
        {
            var token = await TokenAsync(ct) ?? throw new CliException($"Pipe the {name} token in, or set {TokenVariable}.");
            if (!c.Get(local))
            {
                if (c.Get(into) is not null || c.Get(output) is not null || c.Get(projects) is { Length: > 0 } || c.Get(board) is not null
                    || c.Get(columns) is { Length: > 0 })
                {
                    throw new CliException("--project, --board, --column, --import and --out go with --local. Without it, Kupro reads the source itself: pick them with `kupro import mapping`.");
                }

                var created = await (await c.InWorkspaceAsync(ct)).Imports.PostAsync(
                    new CreateImportRequest { SourceKind = kind, BaseUrl = c.Get(url), Token = token }, cancellationToken: ct);
                await c.Out.DoneAsync(created!, $"Created import {created!.Id}. Next: `kupro import mapping {created.Id}`.");
                return;
            }

            var transport = Cli.Runtime.Value?.SourceTransport;
            using var http = new HttpClient(transport ?? new SocketsHttpHandler { DefaultProxyCredentials = CredentialCache.DefaultCredentials }, disposeHandler: transport is null);
            var trelloKey = c.Get(key);
            if (kind == SourceKinds.Trello && trelloKey is null)
            {
                var imports = (await c.InWorkspaceAsync(ct)).Imports;
                try
                {
                    trelloKey = (await imports.TrelloAuthorize.GetAsync(cancellationToken: ct))?.Key;
                }
                catch (ApiException e) when (e.ResponseStatusCode == 503)
                {
                    throw new CliException("This server has no Trello key: give your own with --key.");
                }
            }

            var connector = Connector(kind, name, http, c.Get(url), trelloKey, token);
            var wanted = c.Get(projects) ?? [];
            var file = c.Get(output) ?? new FileInfo(Path.Combine(Path.GetTempPath(), $"kupro-{kind}-{Guid.NewGuid():N}.zip"));

            // --out is written beside itself and moved over it once the read is done, so a failed read keeps an earlier snapshot.
            var part = c.Get(output) is null ? file : new FileInfo($"{file.FullName}.{Guid.NewGuid():N}.part");
            try
            {
                SnapshotWritten written;
                await using (var zip = part.Create())
                {
                    written = await connector.WriteSnapshotAsync(zip, d => Scope(d, wanted, c.Get(board), c.Get(columns) ?? []), cursor: null, includeFiles: true, TimeProvider.System, ct);
                }

                if (part != file)
                {
                    part.MoveTo(file.FullName, overwrite: true);
                }

                if (written.MissingFiles > 0)
                {
                    await c.Out.MessageAsync($"{written.MissingFiles} file(s) couldn't be downloaded from {name}; the import lists them as missing.");
                }

                if (written.Unread > 0)
                {
                    // The snapshot can't fetch them later: only a new export brings them.
                    await c.Out.MessageAsync($"{written.Unread} item(s) couldn't be read from {name}; the import lists them as not read. Export again once {name} reads them.");
                }
            }
            catch (SourceAccessException e)
            {
                part.Delete();
                throw new CliException($"{name} refused the read: {e.Message}");
            }
            catch (HttpRequestException e)
            {
                // Not Kupro: the source is what this machine couldn't reach.
                part.Delete();
                throw new CliException($"Can't reach {name}: {e.Message}");
            }
            catch
            {
                part.Delete();
                throw;
            }

            if (c.Get(output) is not null)
            {
                file.Refresh();
                await c.Out.MessageAsync($"Wrote {file.FullName} ({file.Length / 1024.0 / 1024.0:0.0} MB). Upload it with `kupro import snapshot \"{file.FullName}\"`.");
                return;
            }

            try
            {
                var id = c.Get(into) ?? (await (await c.InWorkspaceAsync(ct)).Imports.PostAsync(new CreateImportRequest { SourceKind = SourceKinds.Snapshot }, cancellationToken: ct))!.Id!.Value;
                await Uploaded(c, id, await UploadAsync(c, id, file, ct));
            }
            finally
            {
                file.Delete();
            }
        });
    }

    private static ISourceConnector Connector(string kind, string name, HttpClient http, string? url, string? key, string token)
    {
        string Url() => url ?? throw new CliException($"Give the {name} address with --url.");
        try
        {
            return Create();
        }
        catch (Exception e) when (e is ArgumentException or SourceAccessException)
        {
            throw new CliException($"--url: {e.Message}");
        }

        ISourceConnector Create() => kind switch
        {
            SourceKinds.Jira => new JiraConnector(http, Url(), token),
            SourceKinds.AzureDevOps => new AzureDevOpsConnector(http, Url(), token),
            SourceKinds.GitHub => new GitHubConnector(http, url, token),
            SourceKinds.Linear => new LinearConnector(http, token),
            SourceKinds.Monday => new MondayConnector(http, token),
            SourceKinds.YouTrack => new YouTrackConnector(http, Url(), token),
            SourceKinds.Trello => new TrelloConnector(http, key ?? throw new CliException("This server has no Trello key: give your own with --key."), token),
            _ => throw new CliException($"Kupro can't read {name} from here."),
        };
    }

    /// <summary>
    /// The projects asked for, by key or ID, and the board by title or ID; a name the source doesn't have is an error,
    /// not an empty read.
    /// </summary>
    private static ReadScope Scope(SnapshotDescription description, IReadOnlyList<string> wanted, string? board, IReadOnlyList<string> columns)
    {
        var ids = wanted.Select(w => description.Projects.FirstOrDefault(p => p.Id == w || string.Equals(p.Key, w, StringComparison.OrdinalIgnoreCase))?.Id
            ?? throw new CliException($"The source has no project {w}. It has: {string.Join(", ", description.Projects.Select(p => p.Key ?? p.Id))}.")).ToList();
        var picks = Columns(description, ids, columns);
        if (board is null)
        {
            return new ReadScope { Projects = ids, Columns = picks };
        }

        var boards = description.Boards.Where(b => b.Id == board || string.Equals(b.Name, board, StringComparison.OrdinalIgnoreCase)).ToList();
        return boards.Count == 1
            ? new ReadScope { Projects = ids, Board = boards[0].Id, Columns = picks }
            : throw new CliException(description.Boards.Count == 0
                ? "This token sees no GitHub projects (v2). An organisation's need Projects (read) on it, a user's a classic token with read:project."
                : $"{(boards.Count == 0 ? "No" : "More than one")} GitHub project is called {board}. Give one of: {string.Join(", ", description.Boards.Select(b => $"{b.Id} ({b.Owner}: {b.Name})"))}.");
    }

    /// <summary>
    /// The <c>--column</c> picks, by board and column title or ID. A board in the read where Kupro would ask which
    /// column fills a role, and no pick says, is an error: the wizard doesn't go on without an answer either.
    /// </summary>
    private static Dictionary<string, IReadOnlyDictionary<string, string>> Columns(SnapshotDescription description, IReadOnlyList<string> projects, IReadOnlyList<string> picks)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var pick in picks)
        {
            var equals = pick.IndexOf('=', StringComparison.Ordinal);
            var colon = equals < 0 ? -1 : pick.LastIndexOf(':', equals);
            if (colon <= 0)
            {
                throw new CliException($"--column {pick}: write it as board:role=column, such as \"Bugs:status=Stage\".");
            }

            var (boardName, role, columnName) = (pick[..colon].Trim(), pick[(colon + 1)..equals].Trim(), pick[(equals + 1)..].Trim());
            var boards = description.Projects.Where(p => p.Id == boardName).ToList() is [_] byBoardId
                ? byBoardId
                : description.Projects.Where(p => string.Equals(p.Name, boardName, StringComparison.OrdinalIgnoreCase)).ToList();
            var project = boards switch
            {
                [var one] => one,
                [] => throw new CliException($"--column {pick}: there is no board {boardName}."),
                _ => throw new CliException($"--column {pick}: {boards.Count} boards are named {boardName}: give its ID ({string.Join(", ", boards.Select(p => p.Id))})."),
            };
            var fits = description.Columns.Where(c => c.Project == project.Id && c.Roles.Contains(role)).ToList();
            if (fits.Count == 0)
            {
                throw new CliException($"--column {pick}: {project.Name} has no column that can be its {role}. Roles: status, people, timeline, date, estimate, points.");
            }

            var named = fits.Where(c => c.Id == columnName).ToList() is [_] byId ? byId : fits.Where(c => string.Equals(c.Name, columnName, StringComparison.OrdinalIgnoreCase)).ToList();
            var column = columnName.Length == 0
                ? ""
                : named switch
                {
                    [var one] => one.Id,
                    [] => throw new CliException($"--column {pick}: {project.Name}'s {role} can be {string.Join(", ", fits.Select(c => c.Name))}."),
                    _ => throw new CliException($"--column {pick}: {project.Name} has {named.Count} columns named {columnName}: give its ID ({string.Join(", ", named.Select(c => c.Id))})."),
                };
            (result.TryGetValue(project.Id, out var roles) ? roles : result[project.Id] = new(StringComparer.Ordinal))[role] = column;
        }

        var read = projects.Count > 0 ? projects.ToHashSet() : [.. description.Projects.Where(p => !p.Archived).Select(p => p.Id)];
        var open = description.Columns.Where(c => c.Ask && c.Role is { } role && read.Contains(c.Project) && result.GetValueOrDefault(c.Project)?.ContainsKey(role) != true).ToList();
        if (open.Count > 0)
        {
            throw new CliException(string.Join(" ", open.Select(c =>
            {
                var board = description.Projects.First(p => p.Id == c.Project).Name;
                var choices = description.Columns.Where(o => o.Project == c.Project && o.Roles.Contains(c.Role!)).Select(o => o.Name);
                return $"{board} has more than one column that could be its {c.Role} ({string.Join(", ", choices)}): say which with --column \"{board}:{c.Role}={c.Name}\".";
            })));
        }

        return result.ToDictionary(r => r.Key, r => (IReadOnlyDictionary<string, string>)r.Value, StringComparer.Ordinal);
    }

    private static Command Create()
    {
        var source = new Argument<string>("source") { Description = "Source kind: azure-devops, linear, trello, jira..." };
        var url = new Option<string?>("--url") { Description = "The source's address (an Azure DevOps organisation, a Jira site)." };
        return new ApiCommand("create", $"Connect a source Kupro reads itself. The token comes from stdin or {TokenVariable}.", "createImport") { source, url }
            .Handle(async (c, ct) =>
            {
                var created = await (await c.InWorkspaceAsync(ct)).Imports.PostAsync(
                    new CreateImportRequest { SourceKind = c.Get(source), BaseUrl = c.Get(url), Token = await TokenAsync(ct) }, cancellationToken: ct);
                await c.Out.DoneAsync(created!, $"Created import {created!.Id}. Next: `kupro import mapping {created.Id}`.");
            });
    }

    private static Command List() => new ApiCommand("list", "The workspace's imports, newest first.", "listImports").Handle(async (c, ct) =>
    {
        var imports = await (await c.InWorkspaceAsync(ct)).Imports.GetAsync(cancellationToken: ct) ?? [];
        await c.Out.ListAsync(imports, ["ID", "SOURCE", "STATE", "AUTO-SYNC", "LAST RUN", "RESULT"], i =>
            [i.Id.ToString(), i.SourceKind, Cli.Dashed(i.State.ToString()!), i.AutoSync == true ? "on" : "off",
                i.LastRun?.CreatedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                i.LastRun is { } r ? $"{Cli.Dashed(r.Kind.ToString()!)} {Cli.Dashed(r.State.ToString()!)}" : null]);
    });

    private static Command Show()
    {
        var id = Id();
        return new ApiCommand("show", "An import and its latest run.", "getImport") { id }.Handle(async (c, ct) =>
        {
            var i = await (await c.InWorkspaceAsync(ct)).Imports[c.Get(id)].GetAsync(cancellationToken: ct);
            await c.Out.ItemAsync(i!, ("Import", i!.Id.ToString()), ("Source", i.SourceKind), ("Address", i.BaseUrl), ("State", Cli.Dashed(i.State.ToString()!)),
                ("Token", i.HasToken == true ? i.TokenRejectedAt is null ? "kept" : "rejected: replace it with `kupro import token`" : null),
                ("Auto-sync", i.AutoSync == true ? "on" : "off"), ("Last run", i.LastRun is { } r ? $"{r.Id} {Cli.Dashed(r.State.ToString()!)}" : null),
                ("People", i.People is { Count: > 0 } people
                    ? string.Join(", ", people.GroupBy(p => p.Outcome).Select(g => $"{g.Count()} {Cli.Dashed(g.Key.ToString()!)}"))
                    : null));
        });
    }

    private static Command Upload()
    {
        var id = Id();
        var file = new Argument<FileInfo>("file") { Description = "A snapshot ZIP, CSV or Kupro export, as the import's source kind says." };
        return new ApiCommand("upload", "Replace the file an import reads; the next run reads this one.", "uploadImportSource") { id, file }.Handle(async (c, ct) =>
            await Uploaded(c, c.Get(id), await UploadAsync(c, c.Get(id), c.Get(file)!, ct)));
    }

    private static Command Source()
    {
        var id = Id();
        return new ApiCommand("source", "What the source holds, read live with the import's token or from the upload: projects, people, types, statuses.", "describeImportSource") { id }
            .Handle(async (c, ct) =>
            {
                var d = await (await c.InWorkspaceAsync(ct)).Imports[c.Get(id)].Source.GetAsync(cancellationToken: ct);
                await c.Out.ItemAsync(d!, ("Projects", string.Join(", ", d!.Projects?.Select(p => p.Key ?? p.Name) ?? [])), ("People", d.People?.Count.ToString(CultureInfo.InvariantCulture)),
                    ("Types", string.Join(", ", d.ItemTypes?.Select(t => t.Name) ?? [])), ("Statuses", string.Join(", ", d.Statuses?.Select(s => s.Name) ?? [])));
            });
    }

    private static Command Csv()
    {
        var id = Id();
        return new ApiCommand("csv-info", "An uploaded CSV again: rows, columns and encoding (--json adds the first rows).", "getImportCsvPreview") { id }
            .Handle(async (c, ct) =>
            {
                var p = await (await c.InWorkspaceAsync(ct)).Imports[c.Get(id)].Source.Csv.GetAsync(cancellationToken: ct);
                await c.Out.ItemAsync(p!, ("Rows", p!.Rows?.ToString(CultureInfo.InvariantCulture)), ("Columns", string.Join(", ", p.Headers ?? [])),
                    ("Encoding", $"{p.Encoding}, '{p.Delimiter}'"));
            });
    }

    private static Command Mapping()
    {
        var id = Id();
        var set = new Option<string?>("--set") { Description = "Save this mapping file (JSON; - for stdin). Without it, prints the mapping in force, or the proposed one." };
        var propose = new Option<bool>("--propose") { Description = "Print the proposed mapping even when one is saved: after changing a CSV's columns, its types and states change too." };
        return new ApiCommand("mapping", "Print or save the mapping: people, projects, Epics that become projects (epicProjects) or stay out (scope.skipEpics) by the IDs `import plan` lists, types, states, fields and effort. Leave milestoneVersions out to make every version with a date a milestone; [] makes none.", "getImportMapping", "setImportMapping") { id, set, propose }
            .Handle(async (c, ct) =>
            {
                var api = (await c.InWorkspaceAsync(ct)).Imports[c.Get(id)].Mapping;
                if (c.Get(set) is { } path)
                {
                    var json = path == "-" ? await (Cli.Runtime.Value?.In ?? Console.In).ReadToEndAsync(ct) : await File.ReadAllTextAsync(path, ct);
                    var mapping = await KiotaJsonSerializer.DeserializeAsync(json, ImportMapping.CreateFromDiscriminatorValue, ct);
                    var saved = await api.PutAsync(mapping!, cancellationToken: ct);
                    await c.Out.DoneAsync(saved!, $"Saved. Next: `kupro import plan {c.Get(id)}`.");
                    return;
                }

                // Always JSON: this is the file to edit and save back.
                var current = await api.GetAsync(r => r.QueryParameters.Propose = c.Get(propose), ct);
                await c.Out.Writer.WriteLineAsync(await KiotaJsonSerializer.SerializeAsStringAsync(current!.Mapping!, serializeOnlyChangedValues: false, ct), ct);
            });
    }

    private static Command Plan()
    {
        var id = Id();
        var noWait = new Option<bool>("--no-wait") { Description = "Start it and return; read it later with `import report`." };
        return new ApiCommand("plan", "Dry run: what a run would create, update and report, with examples. Writes nothing.", "planImport", "getImportRun") { id, noWait }
            .Handle(async (c, ct) =>
            {
                var api = (await c.InWorkspaceAsync(ct)).Imports[c.Get(id)];
                var run = await api.Plan.PostAsync(cancellationToken: ct);
                await ReportAsync(c, api, run!.Id!.Value, !c.Get(noWait), ct);
            });
    }

    private static Command Run()
    {
        var id = Id();
        var noWait = new Option<bool>("--no-wait") { Description = "Start it and return; follow it with `import report`." };
        return new ApiCommand("run", "Run the import (also \"sync now\"). One runs at a time per workspace.", "runImport", "getImportRun") { id, noWait }
            .Handle(async (c, ct) =>
            {
                var api = (await c.InWorkspaceAsync(ct)).Imports[c.Get(id)];
                var run = await api.Runs.PostAsync(cancellationToken: ct);
                await ReportAsync(c, api, run!.Id!.Value, !c.Get(noWait), ct);
            });
    }

    private static Command Runs()
    {
        var id = Id();
        return new ApiCommand("runs", "The import's runs, newest first.", "listImportRuns") { id }.Handle(async (c, ct) =>
        {
            var runs = await (await c.InWorkspaceAsync(ct)).Imports[c.Get(id)].Runs.GetAsync(cancellationToken: ct) ?? [];
            await c.Out.ListAsync(runs, ["ID", "KIND", "STATE", "STARTED", "ISSUES", "UPDATED", "CONFLICTS"], r =>
                [r.Id.ToString(), Cli.Dashed(r.Kind.ToString()!), Cli.Dashed(r.State.ToString()!), r.StartedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                    r.Counts?.Issues?.ToString(CultureInfo.InvariantCulture), r.Counts?.Updated?.ToString(CultureInfo.InvariantCulture), r.Counts?.Conflicts?.ToString(CultureInfo.InvariantCulture)]);
        });
    }

    private static Command Report()
    {
        var id = Id();
        var run = new Argument<Guid?>("run") { Description = "Run id; the latest run if left out.", Arity = ArgumentArity.ZeroOrOne };
        return new ApiCommand("report", "A run's plan or report: counts with examples, conflicts, deletions in the source.", "getImportRun") { id, run }
            .Handle(async (c, ct) =>
            {
                var api = (await c.InWorkspaceAsync(ct)).Imports[c.Get(id)];
                var runId = c.Get(run) ?? (await api.GetAsync(cancellationToken: ct))?.LastRun?.Id ?? throw new CliException("The import hasn't run yet.");
                await ReportAsync(c, api, runId, wait: false, ct);
            });
    }

    private static Command Sync()
    {
        var id = Id();
        var auto = new Option<string>("--auto") { Description = "on or off: run hourly until Finish.", Required = true };
        auto.AcceptOnlyFromAmong("on", "off");
        return new ApiCommand("sync", "Turn hourly auto-sync on or off. To sync now, use `import run`.", "setImportAutoSync") { id, auto }.Handle(async (c, ct) =>
        {
            var i = await (await c.InWorkspaceAsync(ct)).Imports[c.Get(id)].AutoSync.PutAsync(new AutoSyncRequest { Enabled = c.Get(auto) == "on" }, cancellationToken: ct);
            await c.Out.DoneAsync(i!, $"Auto-sync is {(i!.AutoSync == true ? "on" : "off")}.");
        });
    }

    private static Command TrelloAuthorize() =>
        new ApiCommand("trello-authorize", "Trello's page to let Kupro read your boards. Open it, allow access, and import with the token it shows.", "getTrelloAuthorizeLink")
            .Handle(async (c, ct) =>
            {
                var link = await (await c.InWorkspaceAsync(ct)).Imports.TrelloAuthorize.GetAsync(cancellationToken: ct);
                await c.Out.ItemAsync(link!, ("Open", link!.Url));
            });

    private static Command Token()
    {
        var id = Id();
        return new ApiCommand("token", $"Replace the source token (from stdin or {TokenVariable}); the next run continues where the last stopped.", "replaceImportToken") { id }
            .Handle(async (c, ct) =>
            {
                var token = await TokenAsync(ct) ?? throw new CliException($"Pipe the token in, or set {TokenVariable}.");
                var i = await (await c.InWorkspaceAsync(ct)).Imports[c.Get(id)].Token.PutAsync(new ImportTokenRequest { Token = token }, cancellationToken: ct);
                await c.Out.DoneAsync(i!, "Token replaced.");
            });
    }

    private static Command Conflicts()
    {
        var id = Id();
        var all = new Option<bool>("--all") { Description = "Resolved ones too." };
        var keep = new Option<Guid?>("--keep") { Description = "Keep Kupro's value for this conflict." };
        var useSource = new Option<Guid?>("--use-source") { Description = "Use the source's value for this conflict." };
        return new ApiCommand("conflicts", "Fields changed on both sides since the last run; resolve one with --keep or --use-source.",
            "listImportConflicts", "resolveImportConflict") { id, all, keep, useSource }.Handle(async (c, ct) =>
        {
            var api = (await c.InWorkspaceAsync(ct)).Imports[c.Get(id)].Conflicts;
            if ((c.Get(keep), c.Get(useSource)) is var (k, u) && (k ?? u) is { } conflict)
            {
                if (k is not null && u is not null)
                {
                    throw new CliException("Pick one: --keep or --use-source.");
                }

                var resolved = await api[conflict].Resolve.PostAsync(new ResolveConflictRequest { UseSource = u is not null }, cancellationToken: ct);
                await c.Out.DoneAsync(resolved!, u is not null ? "Used the source's value." : "Kept Kupro's value.");
                return;
            }

            var list = await api.GetAsync(r => r.QueryParameters.All = c.Get(all), ct) ?? [];
            await c.Out.ListAsync(list, ["ID", "ISSUE", "FIELD", "KUPRO", "SOURCE"], x => [x.Id.ToString(), x.IssueKey, x.Field, x.Kupro, x.Source]);
        });
    }

    private static Command Undo()
    {
        var id = Id();
        var check = new Option<bool>("--check") { Description = "Only show what Undo would lose and what blocks it." };
        return new ApiCommand("undo", "Delete everything the import created. Refused while records it didn't create point at its issues.", "checkImportUndo", "undoImport") { id, check }
            .Handle(async (c, ct) =>
            {
                var api = (await c.InWorkspaceAsync(ct)).Imports[c.Get(id)].Undo;
                if (c.Get(check))
                {
                    var found = await api.GetAsync(cancellationToken: ct);
                    await Checked(c, found!);
                    return;
                }

                var result = await api.PostAsync(cancellationToken: ct);
                if (result!.Undone != true)
                {
                    await Checked(c, result.Check!);
                    throw new CliException("Undo is blocked: move or delete the records above first, and review the meeting proposals.");
                }

                await c.Out.DoneAsync(result, $"Undone: {result.Issues} issues and what came with them are deleted.");
            });
    }

    private static Command Finish()
    {
        var id = Id();
        return new ApiCommand("finish", "Finish the migration: auto-sync stops and the token is deleted. Aliases and history stay.", "finishImport") { id }
            .Handle(async (c, ct) =>
            {
                var i = await (await c.InWorkspaceAsync(ct)).Imports[c.Get(id)].Finish.PostAsync(cancellationToken: ct);
                await c.Out.DoneAsync(i!, "Finished. The import can no longer run; `kupro import undo` still deletes what it created.");
            });
    }

    private static Command Delete()
    {
        var id = Id();
        return new ApiCommand("delete", "Delete an import that left nothing here: a setup you won't finish, or one that is undone. Its token, file and runs go too. Undo the others first.", "deleteImport") { id }
            .Handle(async (c, ct) =>
            {
                await (await c.InWorkspaceAsync(ct)).Imports[c.Get(id)].DeleteAsync(cancellationToken: ct);
                await c.Out.MessageAsync($"Deleted import {c.Get(id)}.");
            });
    }

    // ---------------------------------------------------------------- shared

    /// <summary>The body is the file itself; the generated client has no way to send one, so this builds the request.</summary>
    private static async Task<ImportUpload> UploadAsync(CommandContext c, Guid id, FileInfo file, CancellationToken ct)
    {
        if (!file.Exists)
        {
            throw new CliException($"There is no file {file.FullName}.");
        }

        await using var content = file.OpenRead();
        var request = (await c.InWorkspaceAsync(ct)).Imports[id].Source.ToPutRequestInformation();
        request.SetStreamContent(content, "application/octet-stream");
        var errors = new Dictionary<string, ParsableFactory<IParsable>> { ["XXX"] = ProblemDetails.CreateFromDiscriminatorValue };
        // The default 100 s covers sending the file and the server storing it: too short for a big one on a slow line.
        using var adapter = c.Session.CreateAdapter(timeout: Timeout.InfiniteTimeSpan);
        return (await adapter.SendAsync(request, ImportUpload.CreateFromDiscriminatorValue, errors, ct))!;
    }

    private static async Task Uploaded(CommandContext c, Guid id, ImportUpload upload)
    {
        if (upload.Csv is { } csv)
        {
            await c.Out.DoneAsync(upload, $"""
                Import {id}: {csv.Rows} rows, columns {string.Join(", ", csv.Headers ?? [])} ({csv.Encoding}, '{csv.Delimiter}').
                {(csv.Columns?.Preset is { } preset ? $"Recognised a {preset} export." : "Mapped the columns by name.")} Check them with `kupro import mapping {id}`, then `kupro import plan {id}`.
                """);
            return;
        }

        await c.Out.DoneAsync(upload, $"Import {id}: {upload.Description?.Projects?.Count ?? 0} projects, {upload.Description?.People?.Count ?? 0} people. Next: `kupro import mapping {id}`.");
    }

    private static async Task ReportAsync(CommandContext c, Api.Api.V1.Workspaces.Item.Imports.Item.ImportsItemRequestBuilder api, Guid runId, bool wait, CancellationToken ct)
    {
        var detail = await api.Runs[runId].GetAsync(cancellationToken: ct);
        while (wait && detail!.Run!.State is ImportRunState.Queued or ImportRunState.Running)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
            detail = await api.Runs[runId].GetAsync(cancellationToken: ct);
        }

        var run = detail!.Run!;
        if (run.State == ImportRunState.Failed)
        {
            throw new CliException($"The run failed: {run.Error}");
        }

        static string? Count(PlanCount? count) => count?.Count is > 0 ? $"{count.Count} (e.g. {string.Join(", ", count.Samples?.Select(s => s.Key ?? s.Title) ?? [])})" : null;
        if (detail.Plan is { } plan)
        {
            await c.Out.ItemAsync(detail, ("Run", run.Id.ToString()), ("State", Cli.Dashed(run.State.ToString()!)), ("Create", Count(plan.Create) ?? "0"),
                ("Update", Count(plan.Update)), ("Conflicts", Count(plan.Conflicts)), ("Keys taken", Count(plan.KeysTaken)), ("Re-parented", Count(plan.Reparented)),
                ("Skipped", Count(plan.SkippedByScope)), ("Deleted there", Count(plan.DeletedInSource)), ("Deleted here", Count(plan.DeletedInKupro)), ("Parent deleted here", Count(plan.UnderDeleted)), ("Not read", Count(plan.Unread)), ("Statuses to check", Count(plan.StatusesToReview)),
                ("Milestones", plan.MilestonesToCreate is > 0
                    ? $"{plan.MilestonesToCreate}{string.Concat(plan.Milestones?.Select(m => $"\n  {m.Date}  {m.Project}  {m.Name}") ?? [])}"
                    : null),
                ("Project keys taken", plan.ProjectKeysTaken is { Count: > 0 } keys ? string.Join(", ", keys) : null),
                ("Comments", plan.Comments?.ToString(CultureInfo.InvariantCulture)), ("Attachments", plan.Attachments?.ToString(CultureInfo.InvariantCulture)),
                ("Time entries", plan.Worklogs is > 0 ? plan.Worklogs.Value.ToString(CultureInfo.InvariantCulture) : null),
                ("Worklogs summed", plan.WorklogsSummed is > 0 ? $"{plan.WorklogsSummed} (by someone skipped, or time registration is off)" : null),
                ("Days over 24 h", Count(plan.LongDays)), ("New Epics", Count(plan.NewEpics)), ("Moved to another Epic", Count(plan.MovedProject)),
                ("Epics", plan.Epics is { Count: > 0 } epics
                    ? string.Concat(epics.Select(e => $"\n  {e.SourceId}  {e.Title} ({string.Join(", ", new[] { e.Status, $"{e.Items} items" }.OfType<string>())})"))
                    : null));
            return;
        }

        var counts = run.Counts;
        await c.Out.ItemAsync(detail, ("Run", run.Id.ToString()), ("State", Cli.Dashed(run.State.ToString()!)),
            ("Created", counts?.Issues?.ToString(CultureInfo.InvariantCulture)), ("Updated", counts?.Updated?.ToString(CultureInfo.InvariantCulture)),
            ("Comments", counts?.Comments?.ToString(CultureInfo.InvariantCulture)), ("Attachments", counts?.Attachments?.ToString(CultureInfo.InvariantCulture)),
            ("Time entries", counts?.TimeEntries is > 0 ? counts.TimeEntries.Value.ToString(CultureInfo.InvariantCulture) : null),
            ("Conflicts", Count(detail.Report?.Conflicts)), ("Deleted there", Count(detail.Report?.DeletedInSource)),
            ("Deleted here", Count(detail.Report?.DeletedInKupro)), ("Parent deleted here", Count(detail.Report?.UnderDeleted)),
            ("Not read", Count(detail.Report?.Unread)),
            ("Per project", detail.Report?.Projects is { Count: > 0 } projects
                ? string.Join("; ", projects.Select(p => $"{p.Project}: {p.Imported} imported, {p.Reparented} re-parented, {p.Conflicts} conflicts"))
                : null),
            ("New Epics", Count(detail.Report?.NewEpics)), ("Moved to another Epic", Count(detail.Report?.MovedProject)));
    }

    private static async Task Checked(CommandContext c, ImportUndoCheck check) =>
        await c.Out.ItemAsync(check, ("Edited since", check.EditedCount is > 0 ? $"{check.EditedCount} ({string.Join(", ", check.Edited ?? [])})" : "none"),
            ("Blocked by", check.BlockerCount is > 0 ? string.Join("; ", check.Blockers?.Select(b => $"{b.Kind} on {b.IssueKey} ({b.Id})") ?? []) : "nothing"));

    /// <summary>From stdin when something is piped in, else KUPRO_IMPORT_TOKEN; never from an argument.</summary>
    private static async Task<string?> TokenAsync(CancellationToken ct)
    {
        if (Environment.GetEnvironmentVariable(TokenVariable) is { Length: > 0 } fromEnv)
        {
            return fromEnv.Trim();
        }

        var input = Cli.Runtime.Value?.In ?? (Console.IsInputRedirected ? Console.In : null);
        return input is null ? null : (await input.ReadToEndAsync(ct)).Trim() is { Length: > 0 } piped ? piped : null;
    }
}
