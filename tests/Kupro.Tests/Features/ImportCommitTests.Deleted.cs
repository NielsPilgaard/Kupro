using System.Net;
using Kupro.Api.Features.Imports;
using Kupro.Import.Snapshot;
using Kupro.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Tests.Features;

/// <summary>Imported issues deleted in Kupro (task 060 §3, ADR-019).</summary>
public sealed partial class ImportCommitTests
{
    private async Task DeleteIssueAsync(string key) =>
        (await _client.DeleteAsync(Url($"issues/{key}"), Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

    [Fact]
    public async Task A_rerun_does_not_bring_back_an_issue_deleted_here_nor_anything_on_it()
    {
        FakeConnector Everything(string title)
        {
            var source = Source(Item("a", key: "WEB-1", title: title), Item("b", key: "WEB-2", title: "Stays"));
            source.Records.AddRange(
            [
                new SourceComment { Id = "k1", Item = "a", Body = "On the deleted one", Created = Created },
                new SourceComment { Id = "k2", Item = "b", Body = "On the other", Created = Created },
            ]);
            return source;
        }

        var import = await ImportedAsync(Everything("Secret title"));
        await DeleteIssueAsync("WEB-1");
        await WithDbAsync(async db => (await db.ImportedItems.SingleAsync(i => i.SourceId == "a", Ct)).LastValues.ShouldBeNull());
        var changed = Everything("Changed in the source");
        changed.Records.Add(new SourceComment { Id = "k3", Item = "a", Body = "New on the deleted one", Created = Created });
        await StoreAsync(import, changed, false, null);

        var plan = await DryRunAsync(import);
        var run = await RerunAsync(import, changed);

        (plan.Create.Count, plan.DeletedInKupro.Count).ShouldBe((0, 1));
        (Counts(run).Issues, Counts(run).Comments).ShouldBe((0, 0));
        Report(run).DeletedInKupro.Count.ShouldBe(1);
        run.Report!.ShouldNotContain("Changed in the source");
        (await KeysAsync()).ShouldBe(["WEB-2"]);
        await WithDbAsync(async db => (await db.Comments.CountAsync(Ct)).ShouldBe(1));
        Report(await RerunAsync(import, changed)).DeletedInKupro.Count.ShouldBe(1, "and the run after that");
    }

    [Fact]
    public async Task A_rerun_leaves_out_a_deleted_issues_history_relations_and_files()
    {
        var source = History();
        var import = await ImportedAsync(source);
        await DeleteIssueAsync("WEB-2");
        source.Records.AddRange(
        [
            new SourceRelation { From = "101", To = "100", Kind = RelationKinds.Blocks, Name = "blocks" },
            new SourceChange { Id = "h9", Item = "101", Actor = "u1", At = Created.AddDays(9), Field = "title", From = "A", To = "B" },
        ]);

        var run = await RerunAsync(import, source);

        (Counts(run).Issues, Counts(run).Relations, Counts(run).Changes, Counts(run).Attachments).ShouldBe((0, 0, 0, 0));
        Report(run).DeletedInKupro.Samples.Single().SourceId.ShouldBe("101");
        (await KeysAsync()).ShouldNotContain("WEB-2");
    }

    [Fact]
    public async Task A_rerun_leaves_out_time_logged_in_the_source_on_a_deleted_issue()
    {
        var import = await WorklogImportAsync();
        (await RunAsync(import, ImportRunKind.Commit)).State.ShouldBe(ImportRunState.Succeeded);
        await DeleteIssueAsync("WEB-1");
        await TimeRegistrationAsync(true);

        var run = await RunAsync(import, ImportRunKind.Commit);

        run.State.ShouldBe(ImportRunState.Succeeded, run.Error);
        Counts(run).TimeEntries.ShouldBe(0);
        await WithDbAsync(async db => (await db.TimeEntries.CountAsync(Ct)).ShouldBe(0));
    }

    [Fact]
    public async Task Items_under_a_deleted_parent_come_in_without_one_and_the_report_lists_them()
    {
        SourceItem Epic() => Item("e", key: "WEB-1", type: "epic");
        var import = await ImportedAsync(Source(Epic()));
        await DeleteIssueAsync("WEB-1");

        var run = await RerunAsync(import, Source(Epic(), Item("t", key: "WEB-2", type: "feature", parent: "e")));

        (await IssueAsync("WEB-2")).Parent.ShouldBeNull();
        var report = Report(run);
        report.UnderDeleted.Samples.Single().Key.ShouldBe("WEB-2");
        report.DeletedInKupro.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_new_item_does_not_get_a_deleted_issues_number()
    {
        var import = await ImportedAsync(Source(Item("a", key: "WEB-1"), Item("b", key: "WEB-2")));
        await DeleteIssueAsync("WEB-2");

        await RerunAsync(import, Source(Item("a", key: "WEB-1"), Item("b", key: "WEB-2"), Item("c", key: "WEB-3"), Item("d")));

        var keys = await KeysAsync();
        keys.Count.ShouldBe(3);
        keys.ShouldNotContain("WEB-2");
    }

    [Fact]
    public async Task A_deleted_key_never_leads_to_the_issue_that_has_it_as_its_old_key()
    {
        await ImportedAsync(Source(Item("a", key: "WEB-1", title: "First")));
        // The same key from another source: it gets a new number and keeps WEB-1 as an alias.
        var source = Source(Item("x", key: "WEB-1", title: "Second"));
        await ImportedAsync(source, await MappingAsync(source) with { Projects = new Dictionary<string, ProjectTarget> { ["p"] = new("WEB", "Web", Existing: true) } });
        var second = (await KeysAsync()).Single(k => k != "WEB-1");
        await WithDbAsync(async db => (await db.IssueAliases.CountAsync(a => a.Alias == "WEB-1", Ct)).ShouldBe(1));
        await DeleteIssueAsync("WEB-1");

        (await _client.GetAsync(Url("issues/WEB-1"), Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _client.DeleteAsync(Url("issues/web-1"), Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await KeysAsync()).ShouldBe([second]);
    }

    [Fact]
    public async Task A_plan_says_a_deleted_number_is_taken_also_when_its_project_is_gone()
    {
        var import = await ImportedAsync(Source(Item("a", key: "WEB-1"), Item("b", key: "WEB-2")));
        await DeleteIssueAsync("WEB-2");
        (await WithImportsAsync(s => s.UndoAsync(import, Ct))).Value!.Undone.ShouldBeTrue();
        await WithDbAsync(async db => (await db.Projects.CountAsync(Ct)).ShouldBe(0));
        var again = Source(Item("a", key: "WEB-1"), Item("b", key: "WEB-2"));

        var plan = await DryRunAsync(await AddImportAsync(again, await MappingAsync(again)));

        plan.KeysTaken.Samples.Single().SourceId.ShouldBe("b");
    }

    [Fact]
    public async Task Leaving_out_an_epic_that_was_deleted_here_does_not_store_its_title()
    {
        var source = OneBigProject();
        var import = await ImportedAsync(source);
        await WithDbAsync(async db =>
        {
            // The Epic alone: everything under it goes its own way.
            var old = await db.Issues.Where(i => i.Title == "Legacy").Select(i => i.Id).SingleAsync(Ct);
            await db.Issues.Where(i => i.ParentId == old).ExecuteUpdateAsync(s => s.SetProperty(i => i.ParentId, (Guid?)null), Ct);
        });
        await DeleteIssueAsync((await KeysAsync()).Single(k => k.EndsWith("-31", StringComparison.Ordinal)));
        var mapping = await EpicMappingAsync(source, ["old"]);
        await WithDbAsync(async db => await db.WorkspaceImports.Where(i => i.Id == import).ExecuteUpdateAsync(s => s.SetProperty(i => i.Mapping, mapping.ToJson()), Ct));

        var plan = await DryRunAsync(import);
        plan.Epics.Single(e => e.SourceId == "old").Title.ShouldBe("#31");
        await RerunAsync(import, source);

        await WithDbAsync(async db =>
        {
            var rows = await db.ImportedItems.Where(i => i.SourceId == "old").Select(i => new { i.SourceKind, i.LastValues }).ToListAsync(Ct);
            rows.ShouldContain(r => r.SourceKind == ImportedKinds.LeftOut);
            rows.ShouldAllBe(r => r.LastValues == null);
        });
    }

    [Fact]
    public async Task Undo_works_after_some_of_its_issues_were_deleted()
    {
        var source = History();
        var import = await ImportedAsync(source);
        await DeleteIssueAsync("WEB-2");

        (await WithImportsAsync(s => s.UndoAsync(import, Ct))).Value!.Undone.ShouldBeTrue();

        await WithDbAsync(async db =>
        {
            (await db.Issues.CountAsync(Ct)).ShouldBe(0);
            (await db.ImportedItems.CountAsync(Ct)).ShouldBe(0);
            (await db.Attachments.CountAsync(Ct)).ShouldBe(0);
        });
    }
}
