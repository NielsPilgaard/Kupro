using Kupro.Api.Features.Sprints;

namespace Kupro.Tests.Features;

/// <summary>Task 048 D9: the next sprint of a series, without a database.</summary>
public sealed class SprintSeriesTests
{
    private static readonly DateOnly Wednesday = new(2026, 12, 16);

    [Fact]
    public void The_next_sprint_takes_the_next_number_the_usual_length_and_starts_after_the_last()
    {
        SprintInSeries[] sprints = [new("Sprint 50", new(2027, 1, 4), new(2027, 1, 15)), new("Sprint 49", new(2026, 12, 21), new(2027, 1, 1))];

        var next = SprintSeries.Next(sprints, Wednesday);

        next.ShouldBe(new SprintInSeries("Sprint 51", new(2027, 1, 18), new(2027, 1, 29)), "Monday to Friday, two weeks, after Sprint 50's Friday");
    }

    [Fact]
    public void A_said_start_wins_and_a_year_starts_on_its_first_monday()
    {
        SprintInSeries[] sprints = [new("Sprint 50", new(2026, 12, 7), new(2026, 12, 20))];

        SprintSeries.Next(sprints, Wednesday, new(2027, 3, 1)).ShouldBe(new SprintInSeries("Sprint 51", new(2027, 3, 1), new(2027, 3, 14)));
        SprintSeries.FirstMonday(2027).ShouldBe(new DateOnly(2027, 1, 4));
        SprintSeries.FirstMonday(2028).ShouldBe(new DateOnly(2028, 1, 3));
        SprintSeries.FirstMonday(2029).ShouldBe(new DateOnly(2029, 1, 1));
        SprintSeries.FirstMonday(new DateOnly(2027, 2, 14)).ShouldBe(new DateOnly(2027, 2, 1));
        SprintSeries.FirstMonday(new DateOnly(2027, 4, 1)).ShouldBe(new DateOnly(2027, 4, 5));
    }

    [Fact]
    public void A_series_that_ended_in_the_past_restarts_on_the_next_monday()
    {
        SprintInSeries[] sprints = [new("Portal 7", new(2026, 10, 5), new(2026, 10, 18))];

        SprintSeries.Next(sprints, Wednesday).ShouldBe(new SprintInSeries("Portal 8", new(2026, 12, 21), new(2027, 1, 3)));
    }

    [Fact]
    public void The_day_after_a_sprint_ending_on_a_friday_is_the_monday_after()
    {
        SprintInSeries[] sprints = [new("Sprint 1", new(2026, 12, 14), new(2026, 12, 18))];

        SprintSeries.Next(sprints, Wednesday).Start.ShouldBe(new DateOnly(2026, 12, 21));
    }

    [Fact]
    public void The_highest_number_of_the_latest_prefix_counts_and_unnumbered_names_count_sprints()
    {
        SprintInSeries[] mixed = [new("Sprint 9", new(2026, 1, 5), new(2026, 1, 18)), new("Sprint 12", new(2026, 2, 2), new(2026, 2, 15)),
            new("Sprint 10", new(2026, 3, 2), new(2026, 3, 15)), new("Hardening", new(2026, 4, 6), new(2026, 4, 12))];
        SprintInSeries[] unnumbered = [new("Kickoff", new(2026, 1, 5), new(2026, 1, 18)), new("Polish", new(2026, 2, 2), new(2026, 2, 15))];

        SprintSeries.Next(mixed, Wednesday).Name.ShouldBe("Sprint 13");
        SprintSeries.Next(mixed, Wednesday).End.ShouldBe(SprintSeries.Next(mixed, Wednesday).Start.AddDays(6), "the latest sprint ran a week");
        SprintSeries.Next(unnumbered, Wednesday).Name.ShouldBe("Sprint 3");
    }

    [Fact]
    public void A_first_sprint_is_sprint_1_for_two_weeks_from_the_next_monday()
    {
        SprintSeries.Next([], Wednesday).ShouldBe(new SprintInSeries("Sprint 1", new(2026, 12, 21), new(2027, 1, 3)));
        SprintSeries.Next([], new DateOnly(2026, 12, 21)).Start.ShouldBe(new DateOnly(2026, 12, 21), "today is a Monday");
    }
}
