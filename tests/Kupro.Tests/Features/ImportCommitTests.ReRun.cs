using System.Net;
using System.Text.Json;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Imports;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Plan;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Sprints;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Kupro.Import.Snapshot;
using Kupro.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kupro.Tests.Features;

/// <summary>Re-runs: per-field updates, conflicts, deltas (task 023, ADR-019 Re-runs and conflicts).</summary>
public sealed partial class ImportCommitTests
{
    private async Task<Guid> ImportedAsync(FakeConnector source, ImportMapping? mapping = null, bool files = false)
    {
        var import = await AddImportAsync(source, mapping ?? await MappingAsync(source), files);
        (await RunAsync(import, ImportRunKind.Commit)).State.ShouldBe(ImportRunState.Succeeded);
        return import;
    }

    private async Task<ImportRun> RerunAsync(Guid import, FakeConnector source, string? cursor = null)
    {
        await StoreAsync(import, source, false, cursor);
        var run = await RunAsync(import, ImportRunKind.Commit);
        run.State.ShouldBe(ImportRunState.Succeeded, run.Error);
        return run;
    }

    private async Task EditAsync(string key, UpdateIssueRequest change) =>
        await ReadAsync<IssueDetail>(await _client.PatchAsJsonAsync(Url($"issues/{key}"), change, Json.Options, Ct), HttpStatusCode.OK);

    private async Task<List<ImportConflict>> ConflictsAsync()
    {
        List<ImportConflict> found = [];
        await WithDbAsync(async db => found = await db.ImportConflicts.AsNoTracking().OrderBy(c => c.Field).ToListAsync(Ct));
        return found;
    }

    private async Task<IssueResult<ImportConflict>> ResolveAsync(Guid import, Guid conflict, bool useSource)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<WorkspaceContext>().SetForSystem(_workspace.Id);
        return await scope.ServiceProvider.GetRequiredService<ImportService>().ResolveConflictAsync(import, conflict, useSource, Ct);
    }

    /// <summary>A re-run writes the source's version 6 as version 4 here, so its numbers stop meaning the same.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_review_a_rerun_brings_goes_to_the_version_here_that_has_its_text(bool editedHere)
    {
        static SourceItem Described(string text) => Item("a", key: "WEB-1") with { Description = text, DescriptionMarkup = MarkupKind.Markdown };
        static SourceDescriptionVersion Version(int number, string? text) => new()
        {
            Item = "a",
            Number = number,
            Current = text is null,
            Body = text,
            Markup = MarkupKind.Markdown,
            Created = Created.AddDays(number),
        };
        static IEnumerable<SourceComment> Review(string id, int version, string quote) =>
        [
            new() { Id = "r-" + id, Item = "a", Body = "Read it.", Markup = MarkupKind.Markdown, Created = Created, ReviewedVersion = version },
            Finding(id, quote),
        ];
        static SourceComment Finding(string id, string quote) => new()
        {
            Id = id,
            Item = "a",
            Body = id,
            Markup = MarkupKind.Markdown,
            Created = Created,
            Review = "r-" + id,
            Finding = new SourceFinding { Quote = quote, Blocking = true },
        };
        var source = Source(Described("Text three"));
        source.Records.AddRange([Version(1, "Text one"), Version(3, null)]);
        var import = await ImportedAsync(source);
        (await IssueAsync("WEB-1")).Version.ShouldBe(3);

        var later = Source(Described("Text six"));
        later.Records.AddRange([Version(1, "Text one"), Version(3, "Text three"), Version(4, "Text four"), Version(6, null)]);
        await RerunAsync(import, later);
        (await IssueAsync("WEB-1")).Version.ShouldBe(4);
        if (editedHere)
        {
            await EditAsync("WEB-1", new UpdateIssueRequest(Description: "Text of ours"));
        }

        later.Records.AddRange([.. Review("first", 1, "one"), .. Review("dropped", 2, "three"), .. Review("old", 3, "three"), .. Review("replaced", 4, "four"), .. Review("new", 6, "six"), .. Review("unknown", 9, "nine")]);
        await RerunAsync(import, later);

        (await GetAsync<List<FeedItem>>(_client, Url("issues/WEB-1/activity"))).Where(f => f.Kind == FeedItemKind.Comment && f.Body != "Read it.")
            .Select(f => (f.Body, f.ReviewedVersion, f.Finding?.Blocking)).ShouldBe(
            [("first", 1, true), ("dropped", 2, true), ("old", 3, true), ("> four\n\nreplaced", null, null), ("new", 4, true), ("> nine\n\nunknown", null, null)], ignoreOrder: true);

        // A finding that comes in a later run finds its review.
        later.Records.Add(Finding("late", "one") with { Review = "r-first" });
        await RerunAsync(import, later);
        var found = (await GetAsync<List<FeedItem>>(_client, Url("issues/WEB-1/activity"))).Where(f => f.Finding is not null).ToDictionary(f => f.Body!, f => f.Finding!.Review);
        found["late"].ShouldBe(found["first"]);
    }

    /// <summary>An edit locks the issue before it drops a text, so a review coming in must wait to see which text is left.</summary>
    [Fact]
    public async Task A_review_that_comes_in_waits_for_an_edit_of_its_text()
    {
        var source = Source(Item("a", key: "WEB-1"));
        var import = await ImportedAsync(source);
        source.Records.Add(new SourceComment { Id = "r", Item = "a", Body = "Read it.", Markup = MarkupKind.Markdown, Created = Created, ReviewedVersion = 1 });
        await StoreAsync(import, source, false, null);
        Guid run = default;
        await WithDbAsync(db => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(Ct);
            await db.Database.ExecuteSqlAsync($"SELECT id FROM issues WHERE workspace_id = {_workspace.Id} FOR NO KEY UPDATE", Ct);
            run = await QueueAsync(import, ImportRunKind.Commit);
            await BlockedByAsync(db, "the import waits for the edit");
            (await db.Reviews.CountAsync(Ct)).ShouldBe(0);
            await tx.CommitAsync(Ct);
        }));

        (await WaitForAsync(run)).State.ShouldBe(ImportRunState.Succeeded);
        await WithDbAsync(async db => (await db.Reviews.CountAsync(Ct)).ShouldBe(1));
    }

    [Fact]
    public async Task A_rerun_applies_what_only_the_source_changed_and_keeps_what_kupro_changed()
    {
        var import = await ImportedAsync(Source(Item("a", key: "WEB-1", title: "Old title")));
        await EditAsync("WEB-1", new UpdateIssueRequest(Priority: IssuePriority.Urgent));

        var run = await RerunAsync(import, Source(Item("a", key: "WEB-1", title: "New title", status: "done") with { Priority = "Low" }));

        var issue = await IssueAsync("WEB-1");
        issue.Title.ShouldBe("New title");
        issue.State.ShouldBe(IssueState.Done);
        issue.CompletedAt.ShouldNotBeNull();
        issue.Priority.ShouldBe(IssuePriority.Urgent, "Kupro's edit wins");

        var counts = Counts(run);
        (counts.Issues, counts.Updated, counts.Conflicts).ShouldBe((0, 1, 1));
        var conflict = (await ConflictsAsync()).Single();
        conflict.Field.ShouldBe(ImportedField.Priority);
        conflict.State.ShouldBe(ImportConflictState.Open);
        var report = JsonSerializer.Deserialize<ImportRunReport>(run.Report!, JsonSerializerOptions.Web)!;
        report.Conflicts.Samples.Single().Key.ShouldBe("WEB-1");
        report.Projects.ShouldBe([new ImportProjectSummary("WEB", Imported: 1, Reparented: 0, Conflicts: 1)]);

        await WithDbAsync(async db =>
        {
            (await db.Issues.CountAsync(Ct)).ShouldBe(1);
            var entry = await db.Activity.SingleAsync(a => a.Kind == "reimported", Ct);
            entry.Via.ShouldBe(Surface.Import);
            var data = JsonElement.Parse(entry.Data!);
            data.GetProperty("title").GetProperty("to").GetString().ShouldBe("New title");
            data.TryGetProperty("priority", out _).ShouldBeFalse();
        });
    }

    [Fact]
    public async Task A_rerun_with_nothing_new_changes_nothing()
    {
        var source = History();
        var import = await ImportedAsync(source);

        var again = await RerunAsync(import, source);

        (Counts(again).Updated, Counts(again).Conflicts).ShouldBe((0, 0));
        await WithDbAsync(async db => (await db.Activity.CountAsync(a => a.Kind == "reimported", Ct)).ShouldBe(0));
    }

    [Fact]
    public async Task Sides_that_reach_the_same_value_have_no_conflict_and_a_source_going_back_settles_one()
    {
        var import = await ImportedAsync(Source(Item("a", key: "WEB-1", title: "One")));
        await EditAsync("WEB-1", new UpdateIssueRequest(Title: "Two"));

        var agreed = await RerunAsync(import, Source(Item("a", key: "WEB-1", title: "Two")));
        (Counts(agreed).Updated, Counts(agreed).Conflicts).ShouldBe((0, 0));

        await EditAsync("WEB-1", new UpdateIssueRequest(Title: "Mine"));
        (await RerunAsync(import, Source(Item("a", key: "WEB-1", title: "Theirs")))).Report!.ShouldNotBeNull();
        (await ConflictsAsync()).Single().State.ShouldBe(ImportConflictState.Open);

        var back = await RerunAsync(import, Source(Item("a", key: "WEB-1", title: "Two")));
        Counts(back).Conflicts.ShouldBe(0);
        (await ConflictsAsync()).Single().State.ShouldBe(ImportConflictState.Settled);
        (await IssueAsync("WEB-1")).Title.ShouldBe("Mine");
    }

    [Fact]
    public async Task Use_source_applies_it_and_keep_closes_it_and_both_stay_closed_until_the_source_changes_again()
    {
        var import = await ImportedAsync(Source(Item("a", key: "WEB-1", title: "One"), Item("b", key: "WEB-2", title: "Uno")));
        await EditAsync("WEB-1", new UpdateIssueRequest(Title: "Mine"));
        await EditAsync("WEB-2", new UpdateIssueRequest(Title: "Mia"));
        var changed = Source(Item("a", key: "WEB-1", title: "Theirs"), Item("b", key: "WEB-2", title: "Sua"));
        await RerunAsync(import, changed);

        Guid IdOf(IEnumerable<ImportConflict> all, string text) => all.Single(c => c.SourceValue!.Contains(text, StringComparison.Ordinal)).Id;
        var conflicts = await ConflictsAsync();
        (await ResolveAsync(import, IdOf(conflicts, "Theirs"), useSource: true)).Error.ShouldBeNull();
        (await ResolveAsync(import, IdOf(conflicts, "Sua"), useSource: false)).Error.ShouldBeNull();

        (await IssueAsync("WEB-1")).Title.ShouldBe("Theirs");
        (await IssueAsync("WEB-2")).Title.ShouldBe("Mia");
        (await ResolveAsync(import, IdOf(conflicts, "Sua"), useSource: true)).Error!.Code.ShouldBe("conflict_resolved");

        var same = await RerunAsync(import, changed);
        Counts(same).Conflicts.ShouldBe(0, "a resolved conflict stays closed while the source holds still");

        var again = await RerunAsync(import, Source(Item("a", key: "WEB-1", title: "Theirs"), Item("b", key: "WEB-2", title: "Nuova")));
        Counts(again).Conflicts.ShouldBe(1);
        var reopened = (await ConflictsAsync()).Single(c => c.State == ImportConflictState.Open);
        reopened.SourceValue!.ShouldContain("Nuova");
        (await IssueAsync("WEB-2")).Title.ShouldBe("Mia");
    }

    [Fact]
    public async Task A_native_issue_taking_the_next_number_gives_the_new_item_an_alias_not_a_failure()
    {
        var import = await ImportedAsync(Source(Item("a", key: "WEB-1")));
        var native = await ReadAsync<IssueDetail>(await _client.PostAsJsonAsync(Url("issues"), new CreateIssueRequest("WEB", "Native"), Json.Options, Ct), HttpStatusCode.Created);
        native.Key.ShouldBe("WEB-2");

        var run = await RerunAsync(import, Source(Item("a", key: "WEB-1"), Item("b", key: "WEB-2", url: "https://src.example/WEB-2")));

        var counts = Counts(run);
        (counts.Issues, counts.Renumbered).ShouldBe((1, 1));
        await WithDbAsync(async db =>
        {
            var aliases = await db.IssueAliases.Join(db.Issues, a => a.IssueId, x => x.Id, (a, x) => new { a.Alias, x.Key, x.Title }).ToListAsync(Ct);
            aliases.Single(a => a.Alias == "WEB-2").Title.ShouldBe("Item b");
            (await db.Issues.CountAsync(Ct)).ShouldBe(3);
        });
    }

    [Fact]
    public async Task A_delta_only_touches_what_it_lists_and_a_new_child_finds_its_imported_parent()
    {
        var import = await ImportedAsync(Source(Item("e", key: "WEB-1", type: "epic"), Item("s", key: "WEB-2", type: "story", parent: "e", url: "https://src.example/2")));

        var delta = Source(
            Item("t", key: "WEB-3", type: "story", parent: "e") with { Description = "See [two](https://src.example/2)", DescriptionMarkup = MarkupKind.Markdown });
        var run = await RerunAsync(import, delta, cursor: "since");

        var child = await IssueAsync("WEB-3");
        child.Parent!.Key.ShouldBe("WEB-1");
        child.Description!.ShouldStartWith("See two (WEB-2)");
        (await IssueAsync("WEB-2")).Title.ShouldBe("Item s");
        Counts(run).DeletedInSource.ShouldBe(0, "a delta says nothing about what it leaves out");
    }

    [Fact]
    public async Task An_item_a_whole_snapshot_no_longer_has_is_left_alone_and_flagged()
    {
        var import = await ImportedAsync(Source(Item("a", key: "WEB-1"), Item("gone", key: "WEB-2", title: "Deleted over there")));

        var run = await RerunAsync(import, Source(Item("a", key: "WEB-1")));

        Counts(run).DeletedInSource.ShouldBe(1);
        JsonSerializer.Deserialize<ImportRunReport>(run.Report!, JsonSerializerOptions.Web)!.DeletedInSource.Samples.Single().Key.ShouldBe("WEB-2");
        (await IssueAsync("WEB-2")).Title.ShouldBe("Deleted over there");
    }

    [Fact]
    public async Task An_item_the_source_could_not_read_is_reported_and_not_taken_for_deleted()
    {
        var import = await ImportedAsync(Source(Item("a", key: "WEB-1"), Item("bad", key: "WEB-2", title: "Unreadable")));
        var next = Source(Item("a", key: "WEB-1"));
        next.Records.Add(new SourceUnread { Id = "bad", Key = "WEB-2", Title = "Unreadable", Reason = "JsonException: bad update" });

        var run = await RerunAsync(import, next);

        Counts(run).DeletedInSource.ShouldBe(0, "it is still there, only unread");
        var report = JsonSerializer.Deserialize<ImportRunReport>(run.Report!, JsonSerializerOptions.Web)!;
        report.Unread.Count.ShouldBe(1);
        report.Unread.Samples.Single().ShouldBe(new PlanSample("bad", "WEB-2", "Unreadable"));
        (await IssueAsync("WEB-2")).Title.ShouldBe("Unreadable");
    }

    [Fact]
    public async Task A_child_whose_parent_could_not_be_read_goes_under_it_once_it_reads()
    {
        var first = Source(Item("c", key: "WEB-2", type: "task", parent: "p"));
        first.Records.Add(new SourceUnread { Id = "p", Key = "WEB-1", Title = "Parent", Reason = "JsonException: bad update" });
        var import = await ImportedAsync(first);
        (await IssueAsync("WEB-2")).Parent.ShouldBeNull();

        await RerunAsync(import, Source(Item("p", key: "WEB-1", type: "feature"), Item("c", key: "WEB-2", type: "task", parent: "p")));

        (await IssueAsync("WEB-2")).Parent!.Key.ShouldBe("WEB-1");
    }

    [Fact]
    public async Task A_changed_fold_leaves_imported_items_in_their_shape()
    {
        var source = Source(
            Item("a", key: "WEB-1", type: "epic"),
            Item("b", key: "WEB-2", type: "feature", parent: "a"),
            Item("c", key: "WEB-3", type: "story", parent: "b"),
            Item("d", key: "WEB-4", type: "task", parent: "c"));
        var mapping = await MappingAsync(source) with { Fold = FoldEnd.Bottom };
        var import = await ImportedAsync(source, mapping);
        await WithDbAsync(async db =>
        {
            var row = await db.WorkspaceImports.SingleAsync(i => i.Id == import, Ct);
            row.Mapping = (mapping with { Fold = FoldEnd.Top }).ToJson();
            await db.SaveChangesAsync(Ct);
        });

        var run = await RerunAsync(import, source);

        (Counts(run).Updated, Counts(run).Conflicts).ShouldBe((0, 0));
        (await IssueAsync("WEB-2")).Type.ShouldBe(IssueType.Feature);
        (await IssueAsync("WEB-2")).Parent!.Key.ShouldBe("WEB-1");
        (await IssueAsync("WEB-4")).Parent!.Key.ShouldBe("WEB-2");
    }

    [Fact]
    public async Task A_new_child_under_an_imported_task_goes_up_and_the_task_stays_a_task()
    {
        var import = await ImportedAsync(Source(Item("e", key: "WEB-1", type: "epic"), Item("t", key: "WEB-2", type: "task", parent: "e")));

        await RerunAsync(import, Source(Item("n", key: "WEB-3", type: "task", parent: "t")), cursor: "since");

        (await IssueAsync("WEB-2")).Type.ShouldBe(IssueType.Task);
        var child = await IssueAsync("WEB-3");
        child.Parent!.Key.ShouldBe("WEB-1");
        child.Relations.ShouldContain(r => r.Type == RelationKind.Relates && r.Issue.Key == "WEB-2");
    }

    [Fact]
    public async Task A_delta_without_a_moved_child_does_not_count_it_as_reparented_again()
    {
        var import = await ImportedAsync(Source(Item("e", key: "WEB-1", type: "epic"), Item("t", key: "WEB-2", type: "task", parent: "e")));
        await RerunAsync(import, Source(Item("n", key: "WEB-3", type: "task", parent: "t")), cursor: "since");
        await StoreAsync(import, Source(Item("x", key: "WEB-4")), false, "since");

        (await DryRunAsync(import)).Reparented.Count.ShouldBe(0);
        var run = await RunAsync(import, ImportRunKind.Commit);
        JsonSerializer.Deserialize<ImportRunReport>(run.Report!, JsonSerializerOptions.Web)!.Projects.Single().Reparented.ShouldBe(0);
    }

    [Fact]
    public async Task A_relation_someone_removed_stays_removed_on_a_rerun()
    {
        static FakeConnector Linked()
        {
            var source = Source(Item("a", key: "WEB-1"), Item("b", key: "WEB-2"));
            source.Records.Add(new SourceRelation { From = "a", To = "b", Kind = RelationKinds.Blocks });
            return source;
        }

        var import = await ImportedAsync(Linked());
        await WithDbAsync(async db => (await db.IssueRelations.ExecuteDeleteAsync(Ct)).ShouldBe(1));

        await RerunAsync(import, Linked());

        await WithDbAsync(async db => (await db.IssueRelations.CountAsync(Ct)).ShouldBe(0));
    }

    [Fact]
    public async Task An_item_the_source_moved_moves_when_kupro_left_it_alone()
    {
        var import = await ImportedAsync(Source(
            Item("e1", key: "WEB-1", type: "epic"), Item("e2", key: "WEB-2", type: "epic"), Item("t", key: "WEB-3", type: "task", parent: "e1")));

        var run = await RerunAsync(import, Source(Item("t", key: "WEB-3", type: "task", parent: "e2")), cursor: "since");

        Counts(run).Updated.ShouldBe(1);
        (await IssueAsync("WEB-3")).Parent!.Key.ShouldBe("WEB-2");
    }

    [Fact]
    public async Task A_holder_keeps_its_checklist_lines_in_place_when_a_delta_lists_only_some()
    {
        var description = Description();
        FakeConnector Card(params SourceItem[] lines)
        {
            var source = new FakeConnector(description with { ItemTypes = [.. description.ItemTypes, new SourceItemType { Id = "check", Name = "Checklist item" }] });
            source.Records.Add(Item("card", key: "WEB-1"));
            source.Records.AddRange(lines);
            return source;
        }

        var import = await ImportedAsync(Card(
            Item("c1", type: "check", parent: "card", title: "First"), Item("c2", type: "check", parent: "card", title: "Second")));

        var run = await RerunAsync(import, Card(Item("c2", type: "check", parent: "card", title: "Second", status: "done")), cursor: "since");

        Counts(run).Updated.ShouldBe(1);
        var text = (await IssueAsync("WEB-1")).Description!;
        text.ShouldContain("- [ ] First\n- [x] Second");
    }

    [Fact]
    public async Task A_rerun_inside_an_active_sprint_writes_the_ledger()
    {
        var source = Source(Item("a", key: "WEB-1") with { Sprint = "sp", EstimateSeconds = 3600 });
        source.Records.Insert(0, new SourceSprint { Id = "sp", Name = "Now", Project = "p", Start = new DateOnly(2030, 1, 1), End = new DateOnly(2030, 1, 14) });
        var import = await ImportedAsync(source);
        await WithDbAsync(async db =>
        {
            var sprint = await db.Sprints.SingleAsync(Ct);
            sprint.State = SprintState.Active;
            await db.SaveChangesAsync(Ct);
        });

        var changed = Source(Item("a", key: "WEB-1") with { Sprint = "sp", EstimateSeconds = 7200 });
        changed.Records.Insert(0, new SourceSprint { Id = "sp", Name = "Now", Project = "p", Start = new DateOnly(2030, 1, 1), End = new DateOnly(2030, 1, 14) });
        await RerunAsync(import, changed);

        await WithDbAsync(async db => (await db.SprintLedger.SumAsync(l => l.ScopeDelta, Ct)).ShouldBe(1));
    }

    [Fact]
    public async Task Merging_a_placeholder_does_not_read_as_an_edit_on_the_next_run()
    {
        var source = Source(Item("a", key: "WEB-1", assignee: "u1"));
        source.Records.Insert(0, new SourcePerson { Id = "u1", Name = "Sofie Larsen" });
        var import = await ImportedAsync(source);
        var placeholder = (await GetAsync<List<MemberResponse>>(_client, Url("members"))).Single(m => m.Status == MemberStatus.Placeholder);

        (await _client.PostAsJsonAsync(Url($"members/{placeholder.Id}/merge"), new MergePlaceholderRequest(_owner), Json.Options, Ct)).IsSuccessStatusCode.ShouldBeTrue();

        var run = await RerunAsync(import, source);

        (Counts(run).Updated, Counts(run).Conflicts).ShouldBe((0, 0));
        (await IssueAsync("WEB-1")).Assignee!.Id.ShouldBe(_owner);
    }

    [Fact]
    public async Task Use_source_refuses_a_value_that_no_longer_fits()
    {
        var import = await ImportedAsync(Source(Item("a", key: "WEB-1") with { Due = new DateOnly(2030, 1, 10) }));
        await EditAsync("WEB-1", new UpdateIssueRequest(DueDate: new DateOnly(2030, 1, 20)));
        await RerunAsync(import, Source(Item("a", key: "WEB-1") with { Due = new DateOnly(2030, 1, 5) }));
        await EditAsync("WEB-1", new UpdateIssueRequest(StartDate: new DateOnly(2030, 1, 15)));

        var refused = await ResolveAsync(import, (await ConflictsAsync()).Single().Id, useSource: true);

        refused.Error!.Code.ShouldBe("invalid_dates");
        (await ConflictsAsync()).Single().State.ShouldBe(ImportConflictState.Open);
    }

    private async Task<ImportPlan> DryRunAsync(Guid import)
    {
        var run = await RunAsync(import, ImportRunKind.DryRun);
        run.State.ShouldBe(ImportRunState.Succeeded, run.Error);
        return JsonSerializer.Deserialize<ImportPlan>(run.Report!, JsonSerializerOptions.Web)!;
    }

    [Fact]
    public async Task The_plan_of_a_rerun_says_what_the_commit_then_does_and_writes_nothing()
    {
        var first = Source(Item("a", key: "WEB-1", title: "One"), Item("b", key: "WEB-2", title: "Uno"), Item("gone", key: "WEB-3"));
        first.Records.Add(new SourceComment { Id = "k1", Item = "a", Body = "Hello", Created = Created });
        var import = await ImportedAsync(first);
        await EditAsync("WEB-2", new UpdateIssueRequest(Title: "Mia"));
        var native = await ReadAsync<IssueDetail>(await _client.PostAsJsonAsync(Url("issues"), new CreateIssueRequest("WEB", "Native"), Json.Options, Ct), HttpStatusCode.Created);
        native.Key.ShouldBe("WEB-4");

        var next = Source(
            Item("a", key: "WEB-1", title: "Two") with { Labels = ["fresh"] },
            Item("b", key: "WEB-2", title: "Sua"),
            Item("new", key: "WEB-4", title: "Wants a taken number"));
        next.Records.AddRange(
        [
            new SourceComment { Id = "k1", Item = "a", Body = "Hello", Created = Created },
            new SourceComment { Id = "k2", Item = "a", Body = "Again", Created = Created },
        ]);
        await StoreAsync(import, next, false, null);

        var plan = await DryRunAsync(import);

        plan.Create.Count.ShouldBe(1);
        plan.Update.Samples.Single().SourceId.ShouldBe("a");
        plan.Conflicts.Samples.Single().ShouldBe(new PlanSample(ImportedField.Title, "WEB-2", "Mia"));
        plan.KeysTaken.Samples.Single().SourceId.ShouldBe("new");
        plan.DeletedInSource.Count.ShouldBe(1);
        plan.LabelsToCreate.ShouldBe(1);
        plan.Comments.ShouldBe(1, "the one already imported isn't counted again");
        await WithDbAsync(async db =>
        {
            (await db.Issues.CountAsync(Ct)).ShouldBe(4);
            (await db.ImportConflicts.CountAsync(Ct)).ShouldBe(0);
            (await db.Labels.CountAsync(Ct)).ShouldBe(0);
            (await db.Members.CountAsync(m => m.Status == MemberStatus.Placeholder, Ct)).ShouldBe(0);
        });

        var counts = Counts(await RunAsync(import, ImportRunKind.Commit));
        (counts.Issues, counts.Updated, counts.Conflicts, counts.Renumbered, counts.DeletedInSource, counts.Labels, counts.Comments)
            .ShouldBe((plan.Create.Count, plan.Update.Count, plan.Conflicts.Count, plan.KeysTaken.Count, plan.DeletedInSource.Count, plan.LabelsToCreate, plan.Comments));
    }

    [Fact]
    public async Task The_plan_says_which_project_keys_block_the_run_and_shows_hours_against_capacity()
    {
        await ReadAsync<ProjectResponse>(await _client.PostAsJsonAsync(Url("projects"), new CreateProjectRequest("WEB", "Web"), Json.Options, Ct), HttpStatusCode.Created);
        var capacity = new SetCapacityRequest([new CapacityEntry(new DateOnly(2030, 1, 1), 3)]);
        (await _client.PutAsJsonAsync(Url("projects/WEB/capacity"), capacity, Json.Options, Ct)).EnsureSuccessStatusCode();

        var source = Source(Item("a", key: "WEB-1") with { EstimateSeconds = 7200 });
        var blocked = await DryRunAsync(await AddImportAsync(source, await MappingAsync(source)));
        blocked.ProjectKeysTaken.ShouldBe(["WEB"]);

        var mapping = await MappingAsync(source) with { Projects = new Dictionary<string, ProjectTarget> { ["p"] = new("WEB", "Web", Existing: true) } };
        var plan = await DryRunAsync(await AddImportAsync(source, mapping));

        plan.ProjectKeysTaken.ShouldBeEmpty();
        var effort = plan.EffortByProject.Single();
        effort.Hours.ShouldBe(2);
        effort.Capacity.Single().People.ShouldBe(3);

        var nowhere = await MappingAsync(source) with { Projects = new Dictionary<string, ProjectTarget> { ["p"] = new("NOPE", "Nope", Existing: true) } };
        (await DryRunAsync(await AddImportAsync(source, nowhere))).ProjectsMissing.ShouldBe(["NOPE"]);
    }

    [Fact]
    public async Task The_plan_counts_sprints_milestones_and_how_many_shapes_a_new_fold_would_change()
    {
        var sample = FakeConnector.Sample();
        var mapping = await MappingAsync(sample) with { MilestoneVersions = ["v1"] };
        var plan = await DryRunAsync(await AddImportAsync(sample, mapping));
        plan.SprintsToCreate.ShouldBe(1);
        plan.MilestonesToCreate.ShouldBe(1);

        var four = Source(
            Item("a", key: "AAA-1", type: "epic"),
            Item("b", key: "AAA-2", type: "feature", parent: "a"),
            Item("c", key: "AAA-3", type: "story", parent: "b"),
            Item("d", key: "AAA-4", type: "task", parent: "c"));
        var kept = await MappingAsync(four) with { Fold = FoldEnd.Bottom, Projects = new Dictionary<string, ProjectTarget> { ["p"] = new("AAA", "A") } };
        var import = await ImportedAsync(four, kept);
        await WithDbAsync(async db =>
        {
            var row = await db.WorkspaceImports.SingleAsync(i => i.Id == import, Ct);
            row.Mapping = (kept with { Fold = FoldEnd.Top }).ToJson();
            await db.SaveChangesAsync(Ct);
        });

        (await DryRunAsync(import)).ShapesDiffer.ShouldBeGreaterThan(0);
    }
}
