using System.Text.Json;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Imports;
using Kupro.Api.Features.Issues;
using Kupro.Import.Snapshot;
using Kupro.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Tests.Features;

/// <summary>Epics as projects (task 055, ADR-019 Epics as projects).</summary>
public sealed partial class ImportCommitTests
{
    /// <summary>One source project: Epics "shop" (four levels), "app" and "old", and a Story under no Epic. Children come first, as a source may list them.</summary>
    private static FakeConnector OneBigProject() => Source(
        Item("task", key: "#14", type: "task", parent: "story"),
        Item("story", key: "#13", type: "story", parent: "feature"),
        Item("feature", key: "#12", type: "feature", parent: "shop"),
        Item("shop", key: "#11", type: "epic", title: "Webshop"),
        Item("app", key: "#21", type: "epic", title: "Mobile app"),
        Item("appfeature", key: "#22", type: "feature", parent: "app"),
        Item("old", key: "#31", type: "epic", title: "Legacy", status: "done"),
        Item("oldfeature", key: "#32", type: "feature", parent: "old"),
        Item("oldstory", key: "#33", type: "story", parent: "oldfeature"),
        Item("loose", key: "#41", type: "story"));

    private static async Task<ImportMapping> EpicMappingAsync(FakeConnector source, string[]? leftOut = null, params (string Epic, string Key)[] projects)
    {
        var mapping = await MappingAsync(source);
        return mapping with
        {
            EpicProjects = projects.ToDictionary(p => p.Epic, p => new ProjectTarget(p.Key, $"Project {p.Key}")),
            Scope = mapping.Scope with { SkipEpics = leftOut ?? [] },
        };
    }

    private async Task<List<string>> KeysAsync()
    {
        List<string> keys = [];
        await WithDbAsync(async db => keys = await db.Issues.AsNoTracking().OrderBy(i => i.Number).Select(i => i.Key).ToListAsync(Ct));
        return keys;
    }

    private static ImportRunReport Report(ImportRun run) => JsonSerializer.Deserialize<ImportRunReport>(run.Report!, JsonSerializerOptions.Web)!;

    [Fact]
    public async Task An_epic_becomes_a_project_and_the_levels_under_it_fit_without_folding()
    {
        var source = OneBigProject();
        source.Records.Add(new SourceComment { Id = "c1", Item = "shop", Body = "Kick-off", Markup = MarkupKind.Plain, Created = Created });
        var import = await AddImportAsync(source, await EpicMappingAsync(source, null, ("shop", "SHOP")));

        var plan = await DryRunAsync(import);
        plan.Reparented.Count.ShouldBe(0);
        plan.FourLevels.ShouldBeFalse("what stays in the source project's own project has three levels, so no end has to fold");

        var run = await RunAsync(import, ImportRunKind.Commit);
        run.State.ShouldBe(ImportRunState.Succeeded, run.Error);
        (Counts(run).Issues, Counts(run).Projects).ShouldBe((plan.Create.Count, 2));
        Report(run).Projects.ShouldBe([new ImportProjectSummary("SHOP", 4, 0, 0), new ImportProjectSummary("WEB", 6, 0, 0)]);

        // Items under another Epic, and under none, stay in the source project's own project.
        (await KeysAsync()).ShouldBe(["SHOP-11", "SHOP-12", "SHOP-13", "SHOP-14", "WEB-21", "WEB-22", "WEB-31", "WEB-32", "WEB-33", "WEB-41"]);
        var (feature, story, task) = (await IssueAsync("SHOP-12"), await IssueAsync("SHOP-13"), await IssueAsync("SHOP-14"));
        (feature.Type, feature.Parent).ShouldBe((IssueType.Epic, null));
        (story.Type, story.Parent!.Key).ShouldBe((IssueType.Feature, "SHOP-12"));
        (task.Type, task.Parent!.Key).ShouldBe((IssueType.Task, "SHOP-13"));
        (await IssueAsync("WEB-22")).Parent!.Key.ShouldBe("WEB-21");

        // The Epic's own content has no place on a project, so it comes along as an Epic with no children.
        var epic = await IssueAsync("SHOP-11");
        (epic.Type, epic.Title, epic.Children.Count).ShouldBe((IssueType.Epic, "Webshop", 0));
        epic.Relations.Single().Issue.Key.ShouldBe("SHOP-12");
        (await GetAsync<List<FeedItem>>(_client, Url("issues/SHOP-11/activity"))).ShouldContain(f => f.Body == "Kick-off");
        await WithDbAsync(async db => (await db.IssueAliases.SingleAsync(a => a.Alias == "#13", Ct)).IssueId.ShouldBe(story.Id));
    }

    [Fact]
    public async Task A_left_out_epic_brings_nothing_over_and_the_plan_counts_it()
    {
        var source = OneBigProject();
        var import = await AddImportAsync(source, await EpicMappingAsync(source, ["old"], ("shop", "SHOP"), ("app", "APP")));

        var plan = await DryRunAsync(import);
        plan.SkippedByScope.Count.ShouldBe(3);
        plan.Epics.Select(e => (e.SourceId, e.Title, e.Items, e.Open, e.Imported)).ShouldBe(
            [("shop", "Webshop", 3, true, false), ("app", "Mobile app", 1, true, false), ("old", "Legacy", 2, false, false)]);

        Counts(await RunAsync(import, ImportRunKind.Commit)).Issues.ShouldBe(plan.Create.Count);
        (await KeysAsync()).ShouldBe(["SHOP-11", "SHOP-12", "SHOP-13", "SHOP-14", "APP-21", "APP-22", "WEB-41"]);

        // A delta names the changed Story only. Its parents were never imported, and it is still left out.
        var run = await RerunAsync(import, Source(Item("oldstory", key: "#33", type: "story", parent: "oldfeature", title: "Edited")), cursor: "since");
        Counts(run).Issues.ShouldBe(0);
        (await KeysAsync()).Count.ShouldBe(7);
        (await DryRunAsync(import)).Epics.ShouldContain(e => e.SourceId == "old" && e.Title == "Legacy", "a left-out Epic can still be taken back in");
    }

    [Fact]
    public async Task The_source_projects_own_project_is_made_only_if_something_lands_in_it()
    {
        var source = Source(Item("shop", key: "#11", type: "epic"), Item("feature", key: "#12", type: "feature", parent: "shop"));
        var import = await AddImportAsync(source, await EpicMappingAsync(source, null, ("shop", "SHOP")));

        Counts(await RunAsync(import, ImportRunKind.Commit)).Projects.ShouldBe(1);

        await WithDbAsync(async db => (await db.Projects.Select(p => p.Key).ToListAsync(Ct)).ShouldBe(["SHOP"]));
    }

    [Fact]
    public async Task A_sprint_becomes_one_per_epic_project_and_each_item_is_in_its_own()
    {
        var source = Source(
            Item("shop", key: "#11", type: "epic"),
            Item("feature", key: "#12", type: "feature", parent: "shop") with { Sprint = "s1" },
            Item("loose", key: "#41", type: "story") with { Sprint = "s1" });
        source.Records.Add(new SourceSprint { Id = "s1", Project = "p", Name = "Sprint 1", Start = new DateOnly(2025, 3, 1), End = new DateOnly(2025, 3, 14) });
        var import = await AddImportAsync(source, await EpicMappingAsync(source, null, ("shop", "SHOP")));

        var plan = await DryRunAsync(import);
        plan.SprintsToCreate.ShouldBe(2);
        Counts(await RunAsync(import, ImportRunKind.Commit)).Sprints.ShouldBe(2);

        await WithDbAsync(async db =>
        {
            var placed = await db.Issues.Where(i => i.SprintId != null).Join(db.Sprints, i => i.SprintId, s => s.Id, (i, s) => i.ProjectId == s.ProjectId).ToListAsync(Ct);
            placed.ShouldBe([true, true]);
        });
    }

    [Fact]
    public async Task A_delta_puts_a_new_item_in_its_epics_project_when_its_parents_did_not_change()
    {
        var source = OneBigProject();
        var import = await ImportedAsync(source, await EpicMappingAsync(source, null, ("shop", "SHOP")));

        await RerunAsync(import, Source(
            Item("task2", key: "#15", type: "task", parent: "story"),
            Item("feature2", key: "#16", type: "feature", parent: "shop"),
            Item("story", key: "#13", type: "story", parent: "feature", title: "Edited")), cursor: "since");

        (await IssueAsync("SHOP-15")).Parent!.Key.ShouldBe("SHOP-13");
        var feature = await IssueAsync("SHOP-16");
        (feature.Type, feature.Parent).ShouldBe((IssueType.Epic, null));
        feature.Relations.Single().Issue.Key.ShouldBe("SHOP-11");
        var edited = await IssueAsync("SHOP-13");
        (edited.Title, edited.Type, edited.Parent!.Key).ShouldBe(("Edited", IssueType.Feature, "SHOP-12"));
    }

    [Fact]
    public async Task An_item_moved_to_another_epic_keeps_its_project_and_key_and_the_report_lists_it()
    {
        var source = OneBigProject();
        var import = await ImportedAsync(source, await EpicMappingAsync(source, null, ("shop", "SHOP"), ("app", "APP")));

        var moved = Source(Item("story", key: "#13", type: "story", parent: "appfeature"), Item("task3", key: "#17", type: "task", parent: "story"));
        await StoreAsync(import, moved, false, "since");
        (await DryRunAsync(import)).MovedProject.Samples.Single().SourceId.ShouldBe("story");
        var run = await RunAsync(import, ImportRunKind.Commit);

        Report(run).MovedProject.Samples.Single().Key.ShouldBe("SHOP-13");
        (await IssueAsync("SHOP-13")).Parent!.Key.ShouldBe("APP-22", "the source's new parent still applies");
        (await IssueAsync("SHOP-17")).Parent!.Key.ShouldBe("SHOP-13", "a new item under it stays with it");

        // Said once: the next run finds it where the last one left it.
        Report(await RerunAsync(import, moved, cursor: "since")).MovedProject.Count.ShouldBe(0);
    }

    [Fact]
    public async Task An_epic_added_after_the_first_run_goes_to_the_source_projects_own_project_and_is_reported()
    {
        var source = OneBigProject();
        var import = await ImportedAsync(source, await EpicMappingAsync(source, null, ("shop", "SHOP")));

        await StoreAsync(import, Source(Item("new", key: "#51", type: "epic", title: "Payments"), Item("newfeature", key: "#52", type: "feature", parent: "new")), false, "since");
        var plan = await DryRunAsync(import);
        plan.NewEpics.Samples.Single().Title.ShouldBe("Payments");
        plan.Epics.Single(e => e.SourceId == "new").Project.ShouldBe("p");
        var run = await RunAsync(import, ImportRunKind.Commit);

        Report(run).NewEpics.Samples.Single().Title.ShouldBe("Payments");
        (Counts(run).Projects, (await IssueAsync("WEB-52")).Parent!.Key).ShouldBe((0, "WEB-51"));
    }

    [Fact]
    public async Task Without_source_levels_a_new_root_with_nothing_under_it_is_no_new_epic()
    {
        static SourceItem Bare(string id, string key, string? parent = null) => Item(id, key: key, type: "none", parent: parent);
        var source = Source(Bare("a", "#1"), Bare("b", "#2", "a"), Bare("c", "#3", "b"), Bare("d", "#4", "c"));
        var import = await ImportedAsync(source, await EpicMappingAsync(source, null, ("a", "SHOP")));

        var run = await RerunAsync(import, Source(Bare("leaf", "#5"), Bare("top", "#6"), Bare("under", "#7", "top")), cursor: "since");

        Report(run).NewEpics.Samples.Select(s => s.Key).ShouldBe(["#6"]);
    }

    [Fact]
    public async Task A_sprint_with_no_items_is_not_counted_for_a_project_the_run_does_not_make()
    {
        var source = Source(Item("shop", key: "#11", type: "epic"), Item("feature", key: "#12", type: "feature", parent: "shop"));
        source.Records.Add(new SourceSprint { Id = "s1", Project = "p", Name = "Sprint 1", Start = new DateOnly(2025, 3, 1), End = new DateOnly(2025, 3, 14) });
        var import = await AddImportAsync(source, await EpicMappingAsync(source, null, ("shop", "SHOP")));

        (await DryRunAsync(import)).SprintsToCreate.ShouldBe(0);
        Counts(await RunAsync(import, ImportRunKind.Commit)).Sprints.ShouldBe(0);
    }

    [Fact]
    public async Task An_epic_made_a_project_after_it_was_imported_takes_only_what_is_new()
    {
        var source = OneBigProject();
        var import = await ImportedAsync(source, await EpicMappingAsync(source, null, ("shop", "SHOP")));
        var later = await EpicMappingAsync(source, null, ("shop", "SHOP"), ("app", "APP"));
        await WithDbAsync(async db =>
        {
            (await db.WorkspaceImports.SingleAsync(i => i.Id == import, Ct)).Mapping = later.ToJson();
            await db.SaveChangesAsync(Ct);
        });

        var run = await RerunAsync(import, Source(
            Item("appfeature", key: "#22", type: "feature", parent: "app", title: "Edited"),
            Item("appfeature2", key: "#23", type: "feature", parent: "app"),
            Item("appstory", key: "#24", type: "story", parent: "appfeature")), cursor: "since");

        (Counts(run).Conflicts, Report(run).MovedProject.Count).ShouldBe((0, 0));
        (await IssueAsync("WEB-22")).Parent!.Key.ShouldBe("WEB-21");
        (await IssueAsync("WEB-24")).Parent!.Key.ShouldBe("WEB-22", "a new Story stays with its Feature");
        var fresh = await IssueAsync("APP-23");
        (fresh.Type, fresh.Parent).ShouldBe((IssueType.Epic, null));
        fresh.Relations.Single().Issue.Key.ShouldBe("WEB-21");
    }

    [Fact]
    public async Task Undo_removes_the_projects_made_from_epics()
    {
        var source = OneBigProject();
        var import = await ImportedAsync(source, await EpicMappingAsync(source, ["old"], ("shop", "SHOP"), ("app", "APP")));

        (await WithImportsAsync(s => s.UndoAsync(import, Ct))).Value!.Undone.ShouldBeTrue();

        await WithDbAsync(async db => (await db.Projects.CountAsync(Ct), await db.Issues.CountAsync(Ct), await db.ImportedItems.CountAsync(Ct)).ShouldBe((0, 0, 0)));
    }

    [Fact]
    public async Task An_epics_project_key_another_project_uses_blocks_the_run()
    {
        var source = OneBigProject();
        var other = await ImportedAsync(Source(Item("x", key: "#1")), (await MappingAsync(source)) with { Projects = new Dictionary<string, ProjectTarget> { ["p"] = new("SHOP", "Other") } });
        other.ShouldNotBe(Guid.Empty);
        var import = await AddImportAsync(source, await EpicMappingAsync(source, null, ("shop", "SHOP")));

        (await DryRunAsync(import)).ProjectKeysTaken.ShouldBe(["SHOP"]);
        (await RunAsync(import, ImportRunKind.Commit)).State.ShouldBe(ImportRunState.Failed);
    }
}
