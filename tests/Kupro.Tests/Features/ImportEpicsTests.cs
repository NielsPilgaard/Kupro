using System.Diagnostics;
using Kupro.Api.Features.Imports;
using Kupro.Api.Features.Issues;

namespace Kupro.Tests.Features;

/// <summary>The pure half of Epics as projects (task 055): which Epic an item is under, and the fit inside an Epic's project.</summary>
public sealed class ImportEpicsTests
{
    private static EpicTree Tree(Dictionary<string, TreeNode> nodes, string[]? decided = null, string[]? imported = null) =>
        new(nodes, decided ?? [], id => imported?.Contains(id) == true);

    [Fact]
    public void Only_a_top_level_item_with_none_above_it_is_offered()
    {
        // Real data has Epics under Features and Stories.
        var tree = Tree(new()
        {
            ["epic"] = new(null, 3),
            ["feature"] = new("epic", 2),
            ["nested"] = new("feature", 3),
            ["loose"] = new(null, 2),
            ["under"] = new("loose", 3),
            ["story"] = new("under", 1),
            ["task"] = new("story", 0),
        });

        tree.Offered.Order().ShouldBe(["epic", "under"]);
        tree.FourLevels.ShouldBeTrue();
        tree.PlaceOf("nested").Epic.ShouldBe("epic");
        tree.PlaceOf("loose").Epic.ShouldBeNull();
        (tree.PlaceOf("task").Epic, tree.RankOf("task")).ShouldBe(("under", 3));
    }

    [Fact]
    public void Without_source_levels_the_roots_are_the_top_and_steps_are_the_ranks()
    {
        var tree = Tree(new() { ["a"] = new(null, null), ["b"] = new("a", null), ["c"] = new("b", null), ["d"] = new("c", null) });

        tree.Offered.ShouldBe(["a"]);
        tree.FourLevels.ShouldBeTrue();
        (tree.RankOf("a"), tree.RankOf("b"), tree.RankOf("d")).ShouldBe((0, 1, 3));
    }

    [Fact]
    public void A_parent_loop_ends_and_a_missing_parent_is_a_root()
    {
        var tree = Tree(new() { ["a"] = new("b", 1), ["b"] = new("a", 0), ["c"] = new("gone", 0) });

        tree.PlaceOf("a").Epic.ShouldBeOneOf("a", null);
        tree.PlaceOf("c").ShouldBe(EpicPlace.Root);
    }

    [Fact]
    public void The_holder_is_the_nearest_imported_item_below_the_epic()
    {
        var tree = Tree(new() { ["epic"] = new(null, 3), ["feature"] = new("epic", 2), ["story"] = new("feature", 1), ["task"] = new("story", 0) }, imported: ["epic", "feature"]);

        tree.PlaceOf("task").Holder.ShouldBe("feature");
        tree.PlaceOf("feature").Holder.ShouldBeNull("the Epic itself decides the project, so it holds nothing");
    }

    [Theory]
    [InlineData(FoldEnd.Bottom)]
    [InlineData(FoldEnd.Top)]
    public void An_epics_project_fits_as_it_is_while_the_rest_folds(FoldEnd fold)
    {
        List<FitInput> items =
        [
            new("e1", IssueType.Epic, "above", 3, Epic: "e1"),
            new("f1", IssueType.Feature, "e1", 2, Epic: "e1", Rank: 1),
            new("s1", IssueType.Task, "f1", 1, Epic: "e1", Rank: 2),
            new("t1", IssueType.Task, "s1", 0, Epic: "e1", Rank: 3),
            new("above", IssueType.Task, null, 1),
            new("e2", IssueType.Epic, null, 3),
            new("f2", IssueType.Feature, "e2", 2),
            new("s2", IssueType.Task, "f2", 1),
            new("t2", IssueType.Task, "s2", 0),
        ];

        var fit = HierarchyFit.Run(items, fold);

        fit.FourLevels.ShouldBeTrue();
        fit.EpicChildren.ShouldBe(["f1"]);
        (fit.Items["e1"].Parent, fit.Items["f1"], fit.Items["s1"], fit.Items["t1"]).ShouldBe(
            (null, new FittedItem("f1", IssueType.Epic, null), new FittedItem("s1", IssueType.Feature, "f1"), new FittedItem("t1", IssueType.Task, "s1")));
        fit.OldParents.ShouldContain(new OldParent("e1", "above"));
        fit.OldParents.ShouldContain(new OldParent("f1", "e1"));
        fit.Reparented.Order().ShouldBe(fold == FoldEnd.Bottom ? ["e1", "t2"] : ["e1"]);
        fit.FoldedTops.Select(t => t.Item).ShouldBe(fold == FoldEnd.Top ? ["f2"] : []);
    }

    [Fact]
    public void A_deep_hand_made_chain_is_placed_without_walking_it_again_per_item()
    {
        var nodes = Enumerable.Range(0, 50_000).ToDictionary(i => $"{i}", i => new TreeNode(i == 0 ? null : $"{i - 1}", null));
        var timer = Stopwatch.StartNew();

        Tree(nodes).PlaceOf("49999").ShouldBe(new EpicPlace("0", null, 49_999));

        timer.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5));
    }
}
