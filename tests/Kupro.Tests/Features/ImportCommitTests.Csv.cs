using System.Globalization;
using System.IO.Compression;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Kupro.Api.Auth;
using Kupro.Api.Common;
using Kupro.Api.Features.Imports;
using Kupro.Api.Features.Issues;
using Kupro.Import.Snapshot;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Tests.Features;

/// <summary>A CSV through the whole pipeline (task 023 acceptance: 1,000 rows; a Danish file in Windows-1252).</summary>
public sealed partial class ImportCommitTests
{
    private async Task<Guid> CsvImportAsync(byte[] csv, Func<ImportMapping, ImportMapping>? adjust = null)
    {
        var created = await WithImportsAsync(s => s.CreateAsync(new CreateImportRequest(SourceKinds.Csv), Ct));
        var import = created.Value!.Id;
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, csv, Ct);
            (await WithImportsAsync(s => s.StoreCsvAsync(import, path, Ct))).Error.ShouldBeNull();
        }
        finally
        {
            File.Delete(path);
        }

        var proposed = await WithImportsAsync(s => s.ProposeMappingAsync(import, Ct));
        proposed.Error.ShouldBeNull();
        var mapping = (adjust ?? (m => m))(proposed.Value!);
        await WithDbAsync(async db =>
            await db.WorkspaceImports.Where(i => i.Id == import).ExecuteUpdateAsync(s => s.SetProperty(i => i.Mapping, mapping.ToJson()), Ct));
        return import;
    }

    /// <summary>10 Epics, 90 Features and 900 Tasks with parents, labels and estimates. Shared with the CLI's test.</summary>
    internal static byte[] ThousandRowCsv()
    {
        var csv = new StringBuilder("Key,Title,Type,Status,Parent,Labels,Estimate,Due\n");
        for (var n = 1; n <= 1000; n++)
        {
            var (type, parent) = n <= 10 ? ("Epic", "") : n <= 100 ? ("Feature", $"CSV-{(n % 10) + 1}") : ("Task", $"CSV-{(n % 90) + 11}");
            csv.Append(CultureInfo.InvariantCulture, $"CSV-{n},Row {n},{type},{(n % 3 == 0 ? "Done" : "To Do")},{parent},\"team-{n % 4}, csv\",{n % 8},2030-01-{(n % 28) + 1:00}\n");
        }

        return Encoding.UTF8.GetBytes(csv.ToString());
    }

    [Fact]
    public async Task A_thousand_row_csv_with_parents_labels_and_estimates_plans_what_it_commits()
    {
        var import = await CsvImportAsync(ThousandRowCsv(), m => m with
        {
            Projects = new Dictionary<string, ProjectTarget> { ["csv"] = new("CSV", "From a spreadsheet") },
        });

        // The wizard's steps read an upload's description the same way as a connected source's.
        var described = await WithImportsAsync(s => s.DescribeAsync(import, Ct));
        described.Value!.Projects.Single().Id.ShouldBe("csv");
        described.Value.ItemTypes.Select(t => t.Name).ShouldBe(["Epic", "Feature", "Task"], ignoreOrder: true);
        var proposed = (await WithImportsAsync(s => s.GetMappingAsync(import, Ct, propose: true))).Value!;
        proposed.Saved.ShouldBeFalse();
        proposed.Mapping.Csv!.Parent.ShouldBe("Parent");

        var dryRun = await RunAsync(import, ImportRunKind.DryRun);
        dryRun.State.ShouldBe(ImportRunState.Succeeded, dryRun.Error);
        var plan = JsonSerializer.Deserialize<ImportPlan>(dryRun.Report!, JsonSerializerOptions.Web)!;
        plan.Create.Count.ShouldBe(1000);

        var commit = await RunAsync(import, ImportRunKind.Commit);
        commit.State.ShouldBe(ImportRunState.Succeeded, commit.Error);
        var counts = Counts(commit);
        counts.Issues.ShouldBe(plan.Create.Count);
        counts.Labels.ShouldBe(plan.LabelsToCreate);

        var task = await IssueAsync("CSV-500");
        task.Parent!.Key.ShouldBe($"CSV-{(500 % 90) + 11}");
        task.Labels.ShouldBe(["csv", "team-0"]);
        task.Effort.ShouldBe(500 % 8);
        (await IssueAsync("CSV-50")).Type.ShouldBe(IssueType.Feature);
        await WithDbAsync(async db => (await db.Issues.CountAsync(Ct)).ShouldBe(1000));

        // A key column makes it re-runnable: nothing is written twice.
        (Counts(await RunAsync(import, ImportRunKind.Commit)).Issues).ShouldBe(0);
    }

    [Fact]
    public async Task A_file_the_import_cannot_take_is_refused_before_it_is_read()
    {
        var answer = await WithImportsAsync(s => new ImportsController(s) { ControllerContext = new() { HttpContext = UnreadableUpload() } }.Upload(Guid.NewGuid(), Ct));

        answer.Result.ShouldBeAssignableTo<ObjectResult>()!.StatusCode.ShouldBe(StatusCodes.Status404NotFound);
    }

    [Fact]
    public async Task An_idempotency_key_does_not_make_the_server_read_an_upload_twice()
    {
        var context = UnreadableUpload();
        context.Request.Headers[IdempotencyMiddleware.Header] = "upload";
        context.SetEndpoint(new Endpoint(null, new(typeof(ImportsController).GetMethod(nameof(ImportsController.Upload))!.GetCustomAttributes(true)), null));
        var reached = false;

        await new IdempotencyMiddleware(_ => { reached = true; return Task.CompletedTask; }, TimeProvider.System).InvokeAsync(context, null!);

        reached.ShouldBeTrue();
    }

    /// <summary>A signed-in person's upload whose body throws when read: a write-only stream.</summary>
    private static DefaultHttpContext UnreadableUpload()
    {
        var context = new DefaultHttpContext { User = new(new ClaimsIdentity([new Claim(KuproClaims.UserId, Guid.NewGuid().ToString())], "test")) };
        context.Request.Method = HttpMethods.Put;
        context.Request.Body = new DeflateStream(Stream.Null, CompressionMode.Compress);
        return context;
    }

    [Fact]
    public async Task A_danish_csv_in_windows_1252_keeps_æøå()
    {
        var bytes = CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetBytes("Titel;Status;Ansvarlig\r\nRød grød med fløde;Færdig;Søren Ærø\r\n");

        var import = await CsvImportAsync(bytes, m => m with
        {
            Csv = m.Csv! with { Title = "Titel", Status = "Status", Assignee = "Ansvarlig" },
            Projects = new Dictionary<string, ProjectTarget> { ["csv"] = new("DK", "Dansk") },
        });

        // After a reload the wizard reads the preview again, with the saved columns.
        var preview = (await WithImportsAsync(s => s.GetCsvPreviewAsync(import, Ct))).Value!;
        (preview.Rows, preview.Encoding, preview.Delimiter).ShouldBe((1, "windows-1252", ";"));
        preview.Samples.Single().ShouldBe(["Rød grød med fløde", "Færdig", "Søren Ærø"]);
        preview.Columns.Assignee.ShouldBe("Ansvarlig");

        (await RunAsync(import, ImportRunKind.Commit)).State.ShouldBe(ImportRunState.Succeeded);

        var issue = await IssueAsync("DK-1");
        issue.Title.ShouldBe("Rød grød med fløde");
        issue.Assignee!.Name.ShouldBe("Søren Ærø");
    }
}
