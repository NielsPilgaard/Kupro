using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Voice;

namespace Kupro.Tests.Voice;

/// <summary>
/// Task 048 §5: a command Kupro didn't understand still helps. What it came close to is offered as a command that
/// works, and the examples follow what was tried, with keys from the workspace. Without a database.
/// </summary>
public sealed class VoiceNearMissTests
{
    private static readonly IssueHint[] Issues =
    [
        new("KUP-3", "Login fejler i Safari", "inProgress", null),
        new("KUP-7", "Eksport af issues til CSV", "done", null),
        new("KUP-12", "Mørk tilstand i mobilappen", "todo", null),
        new("KUP-26", "Slow board on Firefox", "todo", null),
    ];

    private static VoiceContext Context(string said, string? screen = null, string language = "da", string? project = "KUP") => new(
        language, ["KUP: Kupro", "KCM: Kundeportal"], ["Mikkel Dahl", "Søren Kjærgaard", "Anna Lund"], ["Sprint 49", "Sprint 50"], Issues, project,
        screen is null ? null : Issues.FirstOrDefault(i => i.Key == screen) ?? new IssueHint(screen, "On screen", "todo", null), said);

    /// <summary>The reading is nothing, or there would be no near-miss to show.</summary>
    private static VoiceNearMiss Miss(string said, string? screen = null, string language = "da", string? project = "KUP")
    {
        var context = Context(said, screen, language, project);
        VoiceReader.Read(context).Kind.ShouldBe(VoiceKind.None, said);
        return VoiceReader.NearMiss(context);
    }

    [Theory]
    [InlineData("markér den som fædig", "KUP-12", "da", "markér KUP-12 som færdig")]
    [InlineData("den her er fædig", "KUP-12", "da", "markér KUP-12 som færdig")]
    [InlineData("mark this as finsihed", "KUP-12", "en", "mark KUP-12 as done")]
    [InlineData("markér login-fejlen som fædig", null, "da", "markér KUP-3 som færdig")]
    public void A_state_word_a_letter_off_is_suggested_for_the_issue_meant(string said, string? screen, string language, string suggestion) =>
        Miss(said, screen, language).Suggestion.ShouldBe(suggestion);

    [Fact]
    public void A_state_the_issue_already_has_is_not_suggested() => Miss("markér den som fædig", screen: "KUP-7").Suggestion.ShouldBeNull();

    [Fact]
    public void A_key_that_is_not_here_is_not_the_issue_on_screen() =>
        VoiceReader.NearMiss(Context("markér KUP-99 som fædig", screen: "KUP-12")).Suggestion.ShouldBeNull();

    [Fact]
    public void A_key_that_is_not_here_is_not_dropped_for_one_that_is() =>
        VoiceReader.NearMiss(Context("mark KUP-99 and KUP-12 as finsihed", language: "en")).Suggestion.ShouldBeNull();

    [Theory]
    [InlineData("åbn indstilinger", "da", "åbn indstillinger")]
    [InlineData("gå til medlemer", "da", "åbn medlemmer")]
    [InlineData("open setings", "en", "open settings")]
    public void A_page_a_letter_off_is_suggested(string said, string language, string suggestion) =>
        Miss(said, language: language).Suggestion.ShouldBe(suggestion);

    [Fact]
    public void A_change_without_its_issue_gets_that_change_on_a_real_issue()
    {
        var miss = Miss("markér som færdig");

        miss.Suggestion.ShouldBeNull();
        miss.Examples.ShouldBe(["markér KUP-3 som færdig", "åbn KUP-3"]);
    }

    [Fact]
    public void Examples_use_the_issue_on_screen()
    {
        var miss = Miss("vi spiste frokost i kantinen i går", screen: "KUP-12");

        miss.Suggestion.ShouldBeNull();
        miss.Examples.ShouldBe(["markér KUP-12 som færdig", "åbn KUP-12"]);
    }

    [Fact]
    public void An_issue_that_is_done_is_reopened_in_the_example() =>
        Miss("we had lunch in the canteen yesterday", screen: "KUP-7", language: "en").Examples.ShouldBe(["reopen KUP-7", "open KUP-7"]);

    [Theory]
    [InlineData("naviger til kundestyringen", "da", "åbn indstillinger", "vis mine opgaver")]
    [InlineData("take me to the customer thing", "en", "open settings", "show my issues")]
    public void A_navigation_word_gets_pages(string said, string language, string first, string second) =>
        Miss(said, language: language).Examples.ShouldBe([first, second]);

    [Theory]
    [InlineData("luk ikke KUP-3")]
    [InlineData("don't close KUP-3")]
    [InlineData("don't mark this as finsihed")]
    public void A_negation_is_offered_no_change(string said)
    {
        var miss = Miss(said, screen: "KUP-12");

        miss.Suggestion.ShouldBeNull();
        miss.Examples.ShouldAllBe(e => !e.Contains("færdig") && !e.Contains("done"));
    }

    [Fact]
    public void Without_issues_the_examples_are_pages()
    {
        var context = Context("vi spiste frokost i går", project: null) with { Issues = [] };

        VoiceReader.NearMiss(context).Examples.ShouldBe(["vis mine opgaver", "åbn indstillinger"]);
    }

    [Fact]
    public void No_negative_in_the_corpus_is_suggested_a_command()
    {
        foreach (var c in VoiceEval.Corpus().Where(c => c.Negative))
        {
            var context = Context(c.Said, c.Screen?.Issue, c.Lang, c.Screen?.Project ?? "KUP");
            if (VoiceReader.Read(context).Kind == VoiceKind.None)
            {
                VoiceReader.NearMiss(context).Suggestion.ShouldBeNull($"{c.Id}: {c.Said}");
            }
        }
    }

    [Fact]
    public void Every_command_offered_is_understood_offline()
    {
        foreach (var c in VoiceEval.Corpus())
        {
            var context = Context(c.Said, c.Screen?.Issue, c.Lang, c.Screen?.Project ?? "KUP");
            if (VoiceReader.Read(context).Kind != VoiceKind.None)
            {
                continue;
            }

            var miss = VoiceReader.NearMiss(context);
            foreach (var command in miss.Examples.Prepend(miss.Suggestion).OfType<string>())
            {
                VoiceReader.Read(context with { Utterance = command }).Kind.ShouldNotBe(VoiceKind.None, $"{c.Id}: {command}");
            }
        }
    }
}
