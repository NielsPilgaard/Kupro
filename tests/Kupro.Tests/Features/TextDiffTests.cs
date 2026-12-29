using System.Globalization;
using Kupro.Api.Common;

namespace Kupro.Tests.Features;

public sealed class TextDiffTests
{
    [Fact]
    public void Shows_changed_lines_with_three_lines_around_them()
    {
        var from = string.Join('\n', Enumerable.Range(1, 9));

        TextDiff.Unified(from, from.Replace("5", "five", StringComparison.Ordinal), "a", "b")
            .ShouldBe("--- a\n+++ b\n@@ -2,7 +2,7 @@\n 2\n 3\n 4\n-5\n+five\n 6\n 7\n 8\n");
    }

    [Fact]
    public void Changes_far_apart_get_a_hunk_each_and_close_ones_share_it()
    {
        var lines = Enumerable.Range(1, 40).Select(n => n.ToString(CultureInfo.InvariantCulture)).ToList();
        string With(params int[] changed) => string.Join('\n', lines.Select((l, i) => changed.Contains(i + 1) ? l + "!" : l));

        Hunks(TextDiff.Unified(string.Join('\n', lines), With(5, 30), "a", "b")).ShouldBe(["@@ -2,7 +2,7 @@", "@@ -27,7 +27,7 @@"]);
        Hunks(TextDiff.Unified(string.Join('\n', lines), With(5, 12), "a", "b")).ShouldBe(["@@ -2,14 +2,14 @@"]);
    }

    [Theory]
    [InlineData(null, "one\ntwo", "--- a\n+++ b\n@@ -0,0 +1,2 @@\n+one\n+two\n")]
    [InlineData("one", null, "--- a\n+++ b\n@@ -1,1 +0,0 @@\n-one\n")]
    [InlineData("one\ntwo", "one\r\ntwo", "")]
    [InlineData(null, "", "")]
    [InlineData("same", "same", "")]
    public void Handles_empty_texts_and_line_endings(string? from, string? to, string expected) =>
        TextDiff.Unified(from, to, "a", "b").ShouldBe(expected);

    /// <summary>Whatever the texts, applying the diff to the old one gives the new one.</summary>
    [Fact]
    public void Applying_the_diff_gives_the_new_text()
    {
        var random = new Random(91);
        for (var round = 0; round < 300; round++)
        {
            var from = Enumerable.Range(0, random.Next(0, 30)).Select(_ => ((char)('a' + random.Next(4))).ToString()).ToList();
            var to = from.ToList();
            for (var edit = random.Next(0, 8); edit > 0; edit--)
            {
                if (to.Count > 0 && random.Next(2) == 0)
                {
                    to.RemoveAt(random.Next(to.Count));
                }
                else
                {
                    to.Insert(random.Next(to.Count + 1), ((char)('a' + random.Next(6))).ToString());
                }
            }

            Applied(from, TextDiff.Unified(string.Join('\n', from), string.Join('\n', to), "a", "b")).ShouldBe(to);
        }
    }

    [Fact]
    public void Texts_with_nothing_in_common_show_as_one_replaced_block()
    {
        var from = Enumerable.Range(0, TextDiff.MaxEdits).Select(n => $"old {n}").ToList();
        var to = Enumerable.Range(0, TextDiff.MaxEdits).Select(n => $"new {n}").ToList();

        Applied(from, TextDiff.Unified(string.Join('\n', from), string.Join('\n', to), "a", "b")).ShouldBe(to);
    }

    private static IEnumerable<string> Hunks(string diff) => diff.Split('\n').Where(l => l.StartsWith("@@", StringComparison.Ordinal));

    /// <summary>What <c>patch</c> does, strict about positions and context.</summary>
    private static List<string> Applied(List<string> from, string diff)
    {
        var result = new List<string>();
        var at = 0;
        foreach (var line in diff.Split('\n').Skip(2).SkipLast(1))
        {
            if (line.StartsWith("@@", StringComparison.Ordinal))
            {
                var range = line.Split(' ')[1][1..].Split(',').Select(n => int.Parse(n, CultureInfo.InvariantCulture)).ToArray();
                var start = range[1] == 0 ? range[0] : range[0] - 1;
                result.AddRange(from[at..start]);
                at = start;
            }
            else if (line[0] == '+')
            {
                result.Add(line[1..]);
            }
            else
            {
                from[at].ShouldBe(line[1..]);
                at++;
                if (line[0] == ' ')
                {
                    result.Add(line[1..]);
                }
            }
        }

        return [.. result, .. from[at..]];
    }
}
