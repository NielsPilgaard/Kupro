using System.Globalization;
using System.Text;

namespace Kupro.Api.Common;

/// <summary>A unified diff between two texts, line by line (Myers). Windows line endings count as plain ones.</summary>
public static class TextDiff
{
    private const int Context = 3;

    /// <summary>Texts further apart than this many changed lines show as one replaced block, which keeps time and memory bounded.</summary>
    internal const int MaxEdits = 1000;

    /// <summary>Text with <c>\n</c> as its only line ending.</summary>
    public static string PlainNewlines(string text) => text.ReplaceLineEndings("\n");

    /// <summary>The diff with its <c>---</c>/<c>+++</c> header, or an empty string when no line differs.</summary>
    public static string Unified(string? from, string? to, string fromName, string toName)
    {
        var (a, b) = (Lines(from), Lines(to));
        var (removed, added) = Changed(a, b);

        var lines = new List<Line>(Math.Max(a.Length, b.Length));
        for (int i = 0, j = 0; i < a.Length || j < b.Length;)
        {
            if (i < a.Length && removed[i])
            {
                lines.Add(new('-', a[i], i++, j));
            }
            else if (j < b.Length && added[j])
            {
                lines.Add(new('+', b[j], i, j++));
            }
            else
            {
                lines.Add(new(' ', a[i], i++, j++));
            }
        }

        var text = new StringBuilder();
        for (var at = lines.FindIndex(IsChange); at >= 0;)
        {
            // A hunk runs on while the next change is close enough to share its context.
            var last = at;
            int next;
            while ((next = lines.FindIndex(last + 1, IsChange)) >= 0 && next - last <= (2 * Context) + 1)
            {
                last = next;
            }

            var hunk = lines[Math.Max(0, at - Context)..Math.Min(lines.Count, last + Context + 1)];
            text.Append(CultureInfo.InvariantCulture, $"@@ -{Range(hunk, '+', l => l.From)} +{Range(hunk, '-', l => l.To)} @@\n");
            foreach (var line in hunk)
            {
                text.Append(line.Kind).Append(line.Text).Append('\n');
            }

            at = next;
        }

        return text.Length == 0 ? "" : $"--- {fromName}\n+++ {toName}\n{text}";
    }

    private static bool IsChange(Line line) => line.Kind != ' ';

    /// <summary>Start and length of a hunk on one side; <paramref name="other"/> marks the lines only the other side has.</summary>
    private static string Range(List<Line> hunk, char other, Func<Line, int> index)
    {
        var count = hunk.Count(l => l.Kind != other);

        // An empty side points at the line before it, as diff and git write it.
        return string.Create(CultureInfo.InvariantCulture, $"{index(hunk[0]) + (count == 0 ? 0 : 1)},{count}");
    }

    private static string[] Lines(string? text) => string.IsNullOrEmpty(text) ? [] : PlainNewlines(text).Split('\n');

    /// <summary>Which lines of <paramref name="a"/> are gone and which of <paramref name="b"/> are new.</summary>
    private static (bool[] Removed, bool[] Added) Changed(string[] a, string[] b)
    {
        var (removed, added) = (new bool[a.Length], new bool[b.Length]);
        var start = 0;
        while (start < a.Length && start < b.Length && a[start] == b[start])
        {
            start++;
        }

        var (endA, endB) = (a.Length, b.Length);
        while (endA > start && endB > start && a[endA - 1] == b[endB - 1])
        {
            (endA, endB) = (endA - 1, endB - 1);
        }

        // Numbers instead of strings, so comparing two lines costs the same however long they are.
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        int Id(string line) => ids.TryGetValue(line, out var id) ? id : ids[line] = ids.Count;
        var (left, right) = (Array.ConvertAll(a[start..endA], Id), Array.ConvertAll(b[start..endB], Id));
        if (Trace(left, right) is not { } trace)
        {
            Array.Fill(removed, true, start, left.Length);
            Array.Fill(added, true, start, right.Length);
            return (removed, added);
        }

        var (x, y) = (left.Length, right.Length);
        for (var d = trace.Count - 1; d > 0; d--)
        {
            var reach = trace[d];
            int At(int diagonal) => reach[diagonal + d + 1];
            var k = x - y;
            var down = k == -d || (k != d && At(k - 1) < At(k + 1));
            var previous = down ? k + 1 : k - 1;
            x = At(previous);
            y = x - previous;
            if (down)
            {
                added[start + y] = true;
            }
            else
            {
                removed[start + x] = true;
            }
        }

        return (removed, added);
    }

    /// <summary>
    /// Myers' greedy search: per number of edits, how far each diagonal (-d-1 to d+1) had reached before that step. Null
    /// when the texts are more than <see cref="MaxEdits"/> apart.
    /// </summary>
    private static List<int[]>? Trace(int[] a, int[] b)
    {
        var offset = MaxEdits + 1;
        var reach = new int[(2 * offset) + 1];
        var trace = new List<int[]>();
        for (var d = 0; d <= MaxEdits; d++)
        {
            trace.Add(reach[(offset - d - 1)..(offset + d + 2)]);
            for (var k = -d; k <= d; k += 2)
            {
                var x = k == -d || (k != d && reach[offset + k - 1] < reach[offset + k + 1]) ? reach[offset + k + 1] : reach[offset + k - 1] + 1;
                var y = x - k;
                while (x < a.Length && y < b.Length && a[x] == b[y])
                {
                    (x, y) = (x + 1, y + 1);
                }

                reach[offset + k] = x;
                if (x >= a.Length && y >= b.Length)
                {
                    return trace;
                }
            }
        }

        return null;
    }

    private readonly record struct Line(char Kind, string Text, int From, int To);
}
