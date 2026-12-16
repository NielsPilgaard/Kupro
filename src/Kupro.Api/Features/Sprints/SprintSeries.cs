using System.Globalization;
using System.Text.RegularExpressions;

namespace Kupro.Api.Features.Sprints;

/// <summary>A sprint the series already has: its name and dates.</summary>
public sealed record SprintInSeries(string Name, DateOnly Start, DateOnly End);

/// <summary>
/// The next sprint of a project's series (task 048 D9): the next name, the usual length, and a start that follows the last
/// sprint unless one was said. Pure, so voice and any later "new sprint" form share one rule.
/// </summary>
public static partial class SprintSeries
{
    /// <summary>A project's first sprint runs two weeks.</summary>
    public const int DefaultDays = 14;

    /// <param name="sprints">The project's sprints, in any order and state.</param>
    /// <param name="today">Today, in the workspace's time zone.</param>
    /// <param name="start">The first day that was said, if any.</param>
    public static SprintInSeries Next(IReadOnlyList<SprintInSeries> sprints, DateOnly today, DateOnly? start = null)
    {
        var ordered = sprints.OrderBy(s => s.Start).ThenBy(s => s.End).ToList();
        var days = ordered.Count > 0 ? ordered[^1].End.DayNumber - ordered[^1].Start.DayNumber + 1 : DefaultDays;
        var first = start ?? FollowOn(ordered, today);
        return new SprintInSeries(Name(ordered), first, first.AddDays(days - 1));
    }

    /// <summary>The first Monday of a year: where a sprint "for 2027" starts.</summary>
    public static DateOnly FirstMonday(int year) => OnOrAfterMonday(new DateOnly(year, 1, 1));

    /// <summary>The first Monday of a month: where a sprint "in March" starts.</summary>
    public static DateOnly FirstMonday(DateOnly month) => OnOrAfterMonday(new DateOnly(month.Year, month.Month, 1));

    /// <summary>The day after the last sprint ends, past a weekend; a Monday from today when that day is past or there is none.</summary>
    private static DateOnly FollowOn(List<SprintInSeries> ordered, DateOnly today)
    {
        var after = ordered.Count > 0 ? ordered.Max(s => s.End).AddDays(1) : (DateOnly?)null;
        return after is { } day && day >= today
            ? day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? OnOrAfterMonday(day) : day
            : OnOrAfterMonday(today);
    }

    /// <summary>The day itself when it is a Monday, else the Monday after it.</summary>
    public static DateOnly OnOrAfterMonday(DateOnly day) => day.AddDays(((int)DayOfWeek.Monday - (int)day.DayOfWeek + 7) % 7);

    /// <summary>"Sprint 50" is followed by "Sprint 51": the latest numbered name's prefix, one past its highest number.</summary>
    private static string Name(List<SprintInSeries> ordered)
    {
        var numbered = ordered.Select(s => (s.Name, Match: Numbered().Match(s.Name.Trim()))).Where(x => x.Match.Success).ToList();
        if (numbered.Count == 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"Sprint {ordered.Count + 1}");
        }

        var prefix = numbered[^1].Match.Groups["prefix"].Value;
        var highest = numbered.Where(x => x.Match.Groups["prefix"].Value == prefix)
            .Max(x => long.TryParse(x.Match.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0);
        return string.Create(CultureInfo.InvariantCulture, $"{prefix}{highest + 1}");
    }

    [GeneratedRegex(@"^(?<prefix>.*?)(?<n>\d{1,9})$")]
    private static partial Regex Numbered();
}
