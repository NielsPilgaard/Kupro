using System.Globalization;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Voice;

namespace Kupro.Tests.Voice;

/// <summary>
/// Task 048: the offline reader's rules, one table per phrasing family in both languages, without a database. The
/// corpus eval (<see cref="VoiceEvalTests"/>) measures the whole; these name the rule that broke.
/// </summary>
public sealed class VoiceReaderTests
{
    private static readonly IssueHint[] Issues =
    [
        new("KUP-3", "Login fejler i Safari", "inProgress", null),
        new("KUP-7", "Eksport af issues til CSV", "todo", null),
        new("KUP-12", "Mørk tilstand i mobilappen", "todo", null),
        new("KUP-15", "Onboarding-guide for nye brugere", "todo", null),
        new("KUP-22", "Two-factor login for admins", "backlog", null),
        new("KUP-24", "Push notifications for due dates", "inProgress", null),
        new("KUP-26", "Slow board on Firefox", "todo", null),
        new("KUP-30", "Redesign af login-siden", "todo", null),
        new("KUP-33", "Slow search on large projects", "inProgress", null),
    ];

    private static VoiceReading Read(string said, string? screen = null, string language = "da") => VoiceReader.Read(new VoiceContext(
        language, ["KUP: Kupro", "KCM: Kundeportal"], ["Mikkel Dahl", "Søren Kjærgaard", "Mette Ærtebjerg", "Anne-Marie Holm", "Anna Lund", "Anna Bech"],
        ["Sprint 49", "Sprint 50"], Issues, "KUP", screen is null ? null : new IssueHint(screen, "On screen", "todo", null), said));

    private static ExtractedAction One(string said, string? screen = null) => Read(said, screen).Actions.ShouldHaveSingleItem(said);

    [Theory]
    [InlineData("Markér KCM-1 som færdig", "KCM-1", "done")]
    [InlineData("luk KUP-3", "KUP-3", "done")]
    [InlineData("KUP-3 er færdig", "KUP-3", "done")]
    [InlineData("jeg er færdig med KUP-3", "KUP-3", "done")]
    [InlineData("I'm done with KUP-3", "KUP-3", "done")]
    [InlineData("KUP-3 is resolved", "KUP-3", "done")]
    [InlineData("sæt KUP-12 i gang", "KUP-12", "inProgress")]
    [InlineData("jeg går i gang med KUP-12", "KUP-12", "inProgress")]
    [InlineData("start working on KUP-12", "KUP-12", "inProgress")]
    [InlineData("KUP-3 er klar", "KUP-3", "inReview")]
    [InlineData("KUP-3 is ready for review", "KUP-3", "inReview")]
    [InlineData("flyt KUP-3 til gennemgang", "KUP-3", "inReview")]
    [InlineData("genåbn KUP-3", "KUP-3", "todo")]
    [InlineData("reopen KUP-3", "KUP-3", "todo")]
    [InlineData("læg KUP-3 i backloggen", "KUP-3", "backlog")]
    [InlineData("annullér KUP-3", "KUP-3", "canceled")]
    [InlineData("aflys KUP-3", "KUP-3", "canceled")]
    [InlineData("drop KUP-3", "KUP-3", "canceled")]
    public void State_words_in_both_languages(string said, string issue, string state)
    {
        var action = One(said);
        (action.Operation, action.IssueReference, action.Value).ShouldBe((ProposalOperation.State, issue, state));
    }

    [Theory]
    [InlineData("sæt KUP-12 til done")]
    [InlineData("øh, kan du lige sætte KUP-12 til done?")]
    [InlineData("please mark KUP-12 as done")]
    [InlineData("som færdig, KUP-12")]
    [InlineData("um, so, KUP-12, yeah, that's done")]
    [InlineData("KUP-12. Færdig.")]
    public void Politeness_fillers_danglish_and_word_order_do_not_matter(string said)
    {
        var action = One(said);
        (action.IssueReference, action.Value).ShouldBe(("KUP-12", "done"));
    }

    [Theory]
    [InlineData("den her er færdig", "KUP-30")]
    [InlineData("this is done", "KUP-30")]
    [InlineData("markér den som færdig", "KUP-30")]
    [InlineData("close it", "KUP-30")]
    public void This_one_is_the_issue_on_screen(string said, string issue) => One(said, "KUP-30").IssueReference.ShouldBe(issue);

    [Theory]
    [InlineData("login-fejlen er løst", "KUP-3")]
    [InlineData("I'm done with the Safari bug", "KUP-3")]
    [InlineData("jeg går i gang med onboarding-guiden", "KUP-15")]
    [InlineData("smid den mørke tilstand til review", "KUP-12")]
    [InlineData("the push notifications issue is ready for review", "KUP-24")]
    [InlineData("move the Safari bug to the next sprint", "KUP-3")]
    public void Titles_find_the_issue_with_Danish_endings_and_compounds(string said, string issue) => One(said).IssueReference.ShouldBe(issue);

    [Theory]
    [InlineData("login er færdig")]
    [InlineData("the slow one is done")]
    public void A_vague_title_is_left_to_candidates(string said) =>
        VoiceReader.MatchTitles(One(said).IssueReference, Issues, out _).Count.ShouldBeGreaterThan(1);

    [Theory]
    [InlineData("flyt KUP-3 til næste sprint", "next")]
    [InlineData("put KUP-3 in the next sprint", "next")]
    [InlineData("add KUP-3 to the current sprint", "current")]
    [InlineData("tilføj KUP-3 til sprintet", "current")]
    [InlineData("læg KUP-3 i sprint 50", "Sprint 50")]
    [InlineData("move KUP-3 to the next sprint", "next")]
    public void Sprints(string said, string sprint)
    {
        var action = One(said);
        (action.Operation, action.Value).ShouldBe((ProposalOperation.Sprint, sprint));
    }

    [Theory]
    [InlineData("tag KUP-3 ud af sprintet")]
    [InlineData("take KUP-3 out of the sprint")]
    [InlineData("drop KUP-3 from the sprint")]
    public void Out_of_the_sprint_is_no_sprint_and_backlog(string said) =>
        Read(said).Actions.Select(a => (a.Operation, a.Value)).ShouldBe([(ProposalOperation.Sprint, "none"), (ProposalOperation.State, "backlog")]);

    [Theory]
    [InlineData("giv KUP-3 til Søren", "Søren Kjærgaard")]
    [InlineData("assign KUP-3 to Anne-Marie", "Anne-Marie Holm")]
    [InlineData("Anne Marie tager KUP-3", "Anne-Marie Holm")]
    [InlineData("giv KUP-3 til Soren", "Søren Kjærgaard")]
    [InlineData("Ærtebjerg tager KUP-3", "Mette Ærtebjerg")]
    [InlineData("tildel KUP-3 til mig", "me")]
    [InlineData("jeg tager KUP-3", "me")]
    [InlineData("I'll take KUP-3", "me")]
    [InlineData("fjern Mette fra KUP-3", "none")]
    [InlineData("fjern tildelingen fra KUP-3", "none")]
    [InlineData("unassign KUP-3", "none")]
    [InlineData("take Søren off KUP-3", "none")]
    [InlineData("giv KUP-3 til Anna", "Anna")]
    public void People_by_first_full_or_last_name_misheard_or_me_and_never_a_guess(string said, string assignee)
    {
        var action = One(said);
        (action.Operation, action.Value).ShouldBe((ProposalOperation.Assignee, assignee));
    }

    [Theory]
    [InlineData("KUP-3 tager cirka tre timer", "3")]
    [InlineData("estimér KUP-3 til en halv dag", "4")]
    [InlineData("KUP-3 tager halvanden time", "1.5")]
    [InlineData("KUP-3 tager to og en halv dag", "20")]
    [InlineData("KUP-3 is about two days of work", "16")]
    [InlineData("KUP-3 will take half an hour", "0.5")]
    [InlineData("estimate KUP-3 at 5h", "5")]
    [InlineData("KUP-3 tager 90 minutter", "1.5")]
    [InlineData("estimate KUP-3 at a week", "40")]
    public void Estimates_from_digits_number_words_and_units(string said, string hours)
    {
        var action = One(said);
        (action.Operation, action.Value).ShouldBe((ProposalOperation.Estimate, hours));
    }

    [Theory]
    [InlineData("Skriv på KUP-3: virker fint i Chrome, det er kun Safari", "KUP-3", "virker fint i Chrome, det er kun Safari")]
    [InlineData("comment on KUP-3 that it only fails on Safari", "KUP-3", "it only fails on Safari")]
    [InlineData("skriv på login-fejlen: kun privat browsing", "KUP-3", "kun privat browsing")]
    public void Comments_keep_their_words(string said, string issue, string text)
    {
        var action = One(said);
        (action.Operation, action.IssueReference, action.Value).ShouldBe((ProposalOperation.Comment, issue, text));
    }

    [Theory]
    [InlineData("Opret en opgave: eksport virker ikke", "", "Eksport virker ikke")]
    [InlineData("Ny fejl i kundeportalen: upload-knappen forsvinder", "KCM", "Upload-knappen forsvinder")]
    [InlineData("create a task for translating the portal to Swedish", "", "Translating the portal to Swedish")]
    [InlineData("Lav en ny opgave med titlen \"Vi skal bare få det her til at virke nu\".", "", "Vi skal bare få det her til at virke nu")]
    [InlineData("Lav en ny opgave med titlen „Vi skal bare få det her til at virke nu“.", "", "Vi skal bare få det her til at virke nu")]
    public void New_issues_keep_their_words_and_the_project_said(string said, string project, string title)
    {
        var action = One(said);
        (action.Operation, action.IssueReference, action.Value).ShouldBe((ProposalOperation.CreateIssue, project, title));
    }

    [Theory]
    [InlineData("omdøb KUP-3 til Login virker ikke i Safari", "KUP-3", "Login virker ikke i Safari")]
    [InlineData("omdøb lige opgaven KUP-3 til Safari-login", "KUP-3", "Safari-login")]
    [InlineData("ændre titlen på KUP-3 til Safari-login", "KUP-3", "Safari-login")]
    [InlineData("ret titlen på KUP-3: Safari-login", "KUP-3", "Safari-login")]
    [InlineData("kald KUP-3 for Safari-login", "KUP-3", "Safari-login")]
    [InlineData("KUP-3 skal hedde Safari-login", "KUP-3", "Safari-login")]
    [InlineData("omdøb KUP-3, den skal hedde Safari-login", "KUP-3", "Safari-login")]
    [InlineData("rename KUP-3 to Safari login", "KUP-3", "Safari login")]
    [InlineData("change the title of KUP-3 to Safari login", "KUP-3", "Safari login")]
    [InlineData("call KUP-3 Safari login", "KUP-3", "Safari login")]
    [InlineData("give KUP-3 a new title: Safari login", "KUP-3", "Safari login")]
    [InlineData("omdøb den her til Safari-login", "KUP-30", "Safari-login")]
    [InlineData("rename this one to Safari login", "KUP-30", "Safari login")]
    [InlineData("omdøb login-fejlen til Safari-login", "KUP-3", "Safari-login")]
    [InlineData("omdøb \"Slow board on Firefox\" til \"Boardet er langsomt\"", "KUP-26", "Boardet er langsomt")]
    public void Renames_find_the_issue_by_key_screen_or_old_title(string said, string issue, string title)
    {
        var action = One(said, "KUP-30");
        (action.Operation, action.IssueReference, action.Value).ShouldBe((ProposalOperation.Title, issue, title));
    }

    [Theory]
    [InlineData("omdøb KUP-3 til Flyt fakturaer til arkiv", "Flyt fakturaer til arkiv")]
    [InlineData("omdøb KUP-3 til Luk KUP-4 og flyt KUP-5 til næste sprint", "Luk KUP-4 og flyt KUP-5 til næste sprint")]
    [InlineData("rename KUP-3 to Create a new sprint, then close it", "Create a new sprint, then close it")]
    [InlineData("rename KUP-3 to Comment on this: the API", "Comment on this: the API")]
    [InlineData("omdøb KUP-3 til Opret en opgave om moms", "Opret en opgave om moms")]
    [InlineData("omdøb KUP-3 til Hvorfor er login langsomt?", "Hvorfor er login langsomt?")]
    [InlineData("omdøb KUP-3 til Opdater til .NET 11.", "Opdater til .NET 11")]
    [InlineData("rename KUP-3 to Remove the \"beta\" label", "Remove the \"beta\" label")]
    [InlineData("omdøb KUP-3 til Login virker, tak", "Login virker")]
    public void A_new_title_is_kept_word_for_word_and_its_words_are_no_commands(string said, string title)
    {
        var action = One(said);
        (action.Operation, action.IssueReference, action.Value).ShouldBe((ProposalOperation.Title, "KUP-3", title));
    }

    [Fact]
    public void An_old_title_holding_the_word_to_is_matched_whole()
    {
        var action = One("omdøb Eksport af issues til CSV til Eksport til Excel");

        (action.IssueReference, action.Value).ShouldBe(("KUP-7", "Eksport til Excel"));
    }

    [Fact]
    public void A_rename_after_another_change_keeps_both_and_the_issue()
    {
        var actions = Read("luk KUP-3 og omdøb den til Safari-login").Actions;

        actions.Select(a => (a.Operation, a.IssueReference, a.Value)).ShouldBe(
            [(ProposalOperation.State, "KUP-3", "done"), (ProposalOperation.Title, "KUP-3", "Safari-login")]);
    }

    [Theory]
    [InlineData("close KUP-3 and rename this one to Safari login", "en")]
    [InlineData("luk KUP-3 og omdøb den her til Safari login", "da")]
    public void This_one_after_another_change_is_the_issue_on_screen(string said, string language)
    {
        var actions = Read(said, "KUP-30", language).Actions;

        actions.Select(a => (a.Operation, a.IssueReference)).ShouldBe([(ProposalOperation.State, "KUP-3"), (ProposalOperation.Title, "KUP-30")]);
    }

    [Theory]
    [InlineData("luk KUP-7 og omdøb KUP-3 til Hvorfor er login langsomt?", 2)]
    [InlineData("og så omdøb KUP-3 til Hvorfor er login langsomt?", 1)]
    [InlineData("og også omdøb KUP-3 til Hvorfor er login langsomt?", 1)]
    public void A_question_as_the_title_is_no_question_after_other_words_either(string said, int changes)
    {
        var actions = Read(said).Actions;

        actions.Count.ShouldBe(changes);
        (actions[^1].Operation, actions[^1].IssueReference, actions[^1].Value).ShouldBe((ProposalOperation.Title, "KUP-3", "Hvorfor er login langsomt?"));
    }

    [Theory]
    [InlineData("åbn opgaven der hedder Login fejler i Safari")]
    [InlineData("åbn KUP-3, den der hedder noget med login")]
    [InlineData("vis mig opgaven med titlen Login fejler i Safari")]
    [InlineData("okay, open the issue that is called Login fejler i Safari")]
    public void Opening_an_issue_by_what_it_is_called_is_a_place(string said)
    {
        var reading = Read(said);

        (reading.Kind, reading.Navigate?.Issue).ShouldBe((VoiceKind.Navigate, "KUP-3"));
    }

    [Theory]
    [InlineData("open Title", "en")]
    [InlineData("åbn Title", "da")]
    public void A_title_that_is_the_word_title_still_opens(string said, string language)
    {
        var reading = VoiceReader.Read(new VoiceContext(language, ["KUP: Kupro"], [], [], [new("KUP-40", "Title", "todo", null)], "KUP", null, said));

        (reading.Kind, reading.Navigate?.Issue).ShouldBe((VoiceKind.Navigate, "KUP-40"));
    }

    [Theory]
    [InlineData("rename \"This one\" to Clearer name", "en")]
    [InlineData("rename \"Never lose data\" to Keep data", "en")]
    [InlineData("omdøb \"Never lose data\" til Behold data", "da")]
    public void A_quoted_old_title_is_a_title_even_when_it_reads_like_a_pointer_or_a_no(string said, string language)
    {
        IssueHint[] issues = [new("KUP-3", "This one", "todo", null), new("KUP-4", "Never lose data", "todo", null)];
        var reading = VoiceReader.Read(new VoiceContext(language, ["KUP: Kupro"], [], [], issues, "KUP", new IssueHint("KUP-30", "On screen", "todo", null), said));

        var action = reading.Actions.ShouldHaveSingleItem(said);
        (action.Operation, action.IssueReference).ShouldBe((ProposalOperation.Title, said.Contains("This one") ? "KUP-3" : "KUP-4"));
    }

    [Fact]
    public void Words_after_a_quoted_title_are_not_read_so_the_reader_is_unsure()
    {
        var reading = Read("omdøb KUP-3 til \"Safari-login\" og luk den");

        reading.Actions.ShouldHaveSingleItem().Value.ShouldBe("Safari-login");
        reading.Unsure.ShouldBeTrue();
    }

    [Theory]
    [InlineData("opret en opgave: omdøb filerne til små bogstaver", ProposalOperation.CreateIssue)]
    [InlineData("skriv på KUP-3: den skal hedde noget andet", ProposalOperation.Comment)]
    [InlineData("call KUP-3 done", ProposalOperation.State)]
    public void What_was_said_first_owns_the_words(string said, ProposalOperation operation) => One(said, "KUP-30").Operation.ShouldBe(operation);

    [Theory]
    [InlineData("titlen på KUP-3 er dårlig")]
    [InlineData("vi kunne omdøbe KUP-3 til Login?")]
    [InlineData("skal vi lukke KUP-2 og omdøbe KUP-3 til Login?")]
    [InlineData("don't rename KUP-3")]
    [InlineData("don't rename KUP-3 to Login")]
    [InlineData("omdøb ikke KUP-3 til Login")]
    [InlineData("lad være med at omdøbe KUP-3 til Login")]
    [InlineData("skal vi omdøbe KUP-3 til Login?")]
    [InlineData("KUP-3 was renamed to Login")]
    [InlineData("KUP-3 skal ikke hedde Login")]
    [InlineData("omdøb KUP-3")]
    [InlineData("let's call it a day")]
    [InlineData("barnet skal hedde Ida")]
    public void Talk_about_a_title_renames_nothing(string said) => Read(said, "KUP-30").Actions.ShouldBeEmpty();

    [Fact]
    public void A_rename_that_was_negated_leaves_the_other_change()
    {
        var action = One("luk KUP-7, men omdøb ikke KUP-3 til Login");

        (action.Operation, action.IssueReference).ShouldBe((ProposalOperation.State, "KUP-7"));
    }

    [Fact]
    public void Two_changes_in_one_breath_carry_the_issue_over()
    {
        Read("Flyt KUP-12 til næste sprint og giv den til Søren").Actions.Select(a => (a.Operation, a.IssueReference, a.Value))
            .ShouldBe([(ProposalOperation.Sprint, "KUP-12", "next"), (ProposalOperation.Assignee, "KUP-12", "Søren Kjærgaard")]);
        Read("Luk KUP-3 og skriv at det var en cache-fejl").Actions.Select(a => (a.Operation, a.IssueReference, a.Value))
            .ShouldBe([(ProposalOperation.State, "KUP-3", "done"), (ProposalOperation.Comment, "KUP-3", "det var en cache-fejl")]);
        Read("close KUP-26 and KUP-29").Actions.Select(a => a.IssueReference).ShouldBe(["KUP-26", "KUP-29"]);
    }

    [Theory]
    [InlineData("Er KUP-3 færdig?")]
    [InlineData("should we close KUP-3?")]
    [InlineData("KUP-3 er ikke færdig")]
    [InlineData("don't close KUP-3")]
    [InlineData("do not move KUP-3 to the next sprint")]
    [InlineData("lad være med at lukke KUP-3")]
    [InlineData("hvad skal vi have til frokost?")]
    [InlineData("send en mail til kunden")]
    public void Questions_negations_and_chat_change_nothing(string said) => Read(said, "KUP-30").Actions.ShouldBeEmpty();

    [Theory]
    [InlineData("vis mig boardet", VoiceView.Board, "", "", "")]
    [InlineData("åbn KCM-1", VoiceView.Issue, "KCM-1", "", "")]
    [InlineData("hvad har jeg af opgaver?", VoiceView.MyIssues, "", "", "")]
    [InlineData("vis Sørens opgaver på boardet", VoiceView.Board, "", "", "Søren Kjærgaard")]
    [InlineData("åbn boardet for kundeportalen", VoiceView.Board, "", "KCM", "")]
    [InlineData("take me to the roadmap", VoiceView.Plan, "", "", "")]
    [InlineData("Navigeret til Leveranceplanen.", VoiceView.Plan, "", "", "")]
    [InlineData("Ny opgave", VoiceView.NewIssue, "", "", "")]
    [InlineData("opret en opgave i kundeportalen", VoiceView.NewIssue, "", "KCM", "")]
    [InlineData("open the new issue form", VoiceView.NewIssue, "", "", "")]
    [InlineData("Ny opgave tak", VoiceView.NewIssue, "", "", "")]
    [InlineData("åbn opgaveformularen", VoiceView.NewIssue, "", "", "")]
    [InlineData("show me the Safari bug", VoiceView.Issue, "KUP-3", "", "")]
    public void Places(string said, VoiceView view, string issue, string project, string assignee)
    {
        var target = Read(said).Navigate.ShouldNotBeNull(said);
        (target.View, target.Issue, target.Project, target.Assignee).ShouldBe((view, issue, project, assignee));
    }

    [Theory]
    [InlineData("Naviger til AI-indstillinger", VoiceView.AiSettings)]
    [InlineData("open the AI settings", VoiceView.AiSettings)]
    [InlineData("åbn indstillingerne", VoiceView.Settings)]
    [InlineData("settings", VoiceView.Settings)]
    [InlineData("Navigér til Importerer projekt", VoiceView.NewImport)]
    [InlineData("Hvordan importerer jeg et projekt?", VoiceView.NewImport)]
    [InlineData("I want to import a project from Jira", VoiceView.NewImport)]
    [InlineData("how do I import?", VoiceView.NewImport)]
    [InlineData("gå til importer", VoiceView.Imports)]
    [InlineData("go to imports", VoiceView.Imports)]
    [InlineData("where do I find the imports?", VoiceView.Imports)]
    [InlineData("hvor er importerne?", VoiceView.Imports)]
    [InlineData("How do I find the imports?", VoiceView.Imports)]
    [InlineData("how do I open the imports?", VoiceView.Imports)]
    [InlineData("Hvordan ser jeg importerne?", VoiceView.Imports)]
    [InlineData("hvordan finder jeg importerne?", VoiceView.Imports)]
    [InlineData("show me how to import", VoiceView.NewImport)]
    [InlineData("vis medlemmerne", VoiceView.Members)]
    [InlineData("How do I add someone to the workspace?", VoiceView.Members)]
    [InlineData("invitér en kollega", VoiceView.Members)]
    [InlineData("opret et nyt projekt", VoiceView.NewProject)]
    [InlineData("create a new project", VoiceView.NewProject)]
    [InlineData("gå til tidsregistrering", VoiceView.Time)]
    [InlineData("show my time", VoiceView.Time)]
    [InlineData("vis teamets tid", VoiceView.TeamTime)]
    [InlineData("show the team's hours", VoiceView.TeamTime)]
    public void Pages_and_how_to_questions_open_the_page_where_it_is_done(string said, VoiceView view)
    {
        var reading = Read(said);
        (reading.Kind, reading.Navigate, reading.Unsure).ShouldBe((VoiceKind.Navigate, new HeardTarget(view, "", "", "", ""), false), said);
    }

    [Theory]
    [InlineData("vi har nye medlemmer")]
    [InlineData("vi har medlemmer")]
    [InlineData("the settings are ugly")]
    [InlineData("gå ikke til indstillingerne")]
    [InlineData("fjern et medlem")]
    [InlineData("slet projektet")]
    [InlineData("er importen færdig?")]
    [InlineData("are the settings broken?")]
    [InlineData("invitér Søren")]
    [InlineData("The members are here")]
    [InlineData("medlemmerne er her")]
    [InlineData("the settings are on")]
    [InlineData("importen skal med")]
    public void Talk_about_a_page_opens_nothing(string said) => Read(said).Kind.ShouldBe(VoiceKind.None, said);

    [Theory]
    [InlineData("åbn indstillinger", "KUP-40")]
    [InlineData("kan du vise indstillinger, tak", "KUP-40")]
    [InlineData("open import please", "KUP-41")]
    [InlineData("vis vis medlemmer", "KUP-42")]
    [InlineData("åbn indstillingerne", null)]
    [InlineData("indstillinger", null)]
    [InlineData("go to imports", null)]
    [InlineData("where do I find import?", null)]
    [InlineData("show my time", null)]
    public void An_issue_titled_like_a_page_opens_by_its_exact_title(string said, string? issue)
    {
        IssueHint[] issues =
        [
            new("KUP-40", "Indstillinger", "todo", null), new("KUP-41", "Import", "todo", null), new("KUP-42", "Vis medlemmer", "todo", null),
            new("KUP-43", "My time", "todo", null), new("KUP-44", "My time", "todo", null),
        ];
        var reading = VoiceReader.Read(new VoiceContext("da", ["KUP: Kupro"], [], [], issues, "KUP", null, said));

        reading.Kind.ShouldBe(VoiceKind.Navigate, said);
        (reading.Navigate!.View == VoiceView.Issue, reading.Navigate.Issue).ShouldBe((issue is not null, issue ?? ""), said);
    }

    [Theory]
    [InlineData("vis den her opgave")]
    [InlineData("vis fejl i kundeportalen")]
    public void A_bare_issue_word_is_no_new_issue_form(string said) =>
        Read(said).Navigate?.View.ShouldNotBe(VoiceView.NewIssue, said);

    [Fact]
    public void When_the_model_and_the_reader_hear_different_issues_the_change_waits()
    {
        static VoiceReading Of(string issue) => new(VoiceKind.Operations, [new ExtractedAction(ProposalOperation.State, issue, "done", 0.95, "")], null, null);

        VoiceService.Reconcile(Of("KUP-13"), Of("KUP-30")).Actions.ShouldHaveSingleItem().Confidence.ShouldBeLessThan(VoiceService.SureConfidence);
        VoiceService.Reconcile(Of("KUP-30"), Of("KUP-30")).Actions.ShouldHaveSingleItem().Confidence.ShouldBe(0.95);
        VoiceService.Reconcile(Of("login-fejlen"), Of("KUP-3")).Actions.ShouldHaveSingleItem().Confidence.ShouldBe(0.95);
    }

    [Theory]
    [InlineData("luk KUP-3", false)]
    [InlineData("move KUP-12 to the next sprint", false)]
    [InlineData("åbn tavlen", false)]
    [InlineData("Login fejler i Safari er færdig", false)]
    [InlineData("Abandon KUP-28", true)]
    [InlineData("KUP-25 goes to Anne-Marie", true)]
    [InlineData("Open the board for the customer portal", true)]
    [InlineData("New issue on the customer portal: two-factor login", true)]
    [InlineData("the login thing is done", true)]
    public void Words_the_reader_could_not_place_make_it_unsure(string said, bool unsure)
    {
        var reading = Read(said);
        reading.Kind.ShouldNotBe(VoiceKind.None, said);
        reading.Unsure.ShouldBe(unsure, said);
    }

    /// <summary>Wednesday 16 December 2026.</summary>
    private static VoiceReading ReadOn(string said) => VoiceReader.Read(new VoiceContext(
        "da", ["KUP: Kupro", "KCM: Kundeportal"], [], ["Sprint 49", "Sprint 50"], Issues, "KUP", null, said, new DateOnly(2026, 12, 16)));

    [Theory]
    [InlineData("Lad os lave et nyt sprint for 2027", "", "2027-01-04")]
    [InlineData("Nyt sprint", "", "")]
    [InlineData("opret et sprint", "", "")]
    [InlineData("lav endnu et sprint i kundeportalen", "KCM", "")]
    [InlineData("Opret et nyt sprint for KCM der starter 1. februar 2027", "KCM", "2027-02-01")]
    [InlineData("lav et nyt sprint fra den 4. januar", "", "2027-01-04")]
    [InlineData("lav et nyt sprint fra 20. december", "", "2026-12-20")]
    [InlineData("nyt sprint fra næste mandag", "", "2026-12-21")]
    [InlineData("nyt sprint på fredag", "", "2026-12-18")]
    [InlineData("planlæg et nyt sprint i næste uge", "", "2026-12-21")]
    [InlineData("opret et nyt sprint i marts", "", "2027-03-01")]
    [InlineData("nyt sprint i december", "", "2026-12-21")]
    [InlineData("new sprint in November", "", "2027-11-01")]
    [InlineData("lav et nyt sprint for næste år", "", "2027-01-04")]
    [InlineData("nyt sprint i morgen", "", "2026-12-17")]
    [InlineData("Create a new sprint starting next Monday", "", "2026-12-21")]
    [InlineData("Create a new sprint for KCM starting February 1st 2027", "KCM", "2027-02-01")]
    [InlineData("Can you set up a new sprint starting January 4th, 2027", "", "2027-01-04")]
    [InlineData("add another sprint from 2027-02-15", "", "2027-02-15")]
    [InlineData("new sprint on the 4th of January", "", "2027-01-04")]
    [InlineData("lav et nyt sprint i maj", "", "2027-05-03")]
    [InlineData("new sprint in May", "", "2027-05-03")]
    [InlineData("nyt sprint i feb.", "", "2027-02-01")]
    public void A_new_sprint_names_its_project_and_first_day(string said, string project, string start)
    {
        var reading = ReadOn(said);
        var action = reading.Actions.ShouldHaveSingleItem(said);
        (action.Operation, action.IssueReference, action.Value).ShouldBe((ProposalOperation.CreateSprint, project, start), said);
        reading.Unsure.ShouldBeFalse(said);
    }

    [Theory]
    [InlineData("skal vi lave et nyt sprint?")]
    [InlineData("lad være med at lave et nyt sprint")]
    [InlineData("lav ikke et nyt sprint")]
    [InlineData("vi har lavet et nyt sprint")]
    [InlineData("vi talte om et nyt sprint")]
    [InlineData("det nye sprint starter på mandag")]
    [InlineData("Don't create a new sprint")]
    [InlineData("I created a new sprint yesterday")]
    [InlineData("The new sprint starts on Monday")]
    [InlineData("flyt KUP-3 til et nyt sprint")]
    public void Talk_about_a_new_sprint_creates_nothing(string said) =>
        ReadOn(said).Actions.ShouldBeEmpty(said);

    [Theory]
    [InlineData("2027-02-15", "2027-02-15")]
    [InlineData("2027", "2027-01-04")]
    [InlineData("2027-03", "2027-03-01")]
    [InlineData("", null)]
    [InlineData("Sprint 51", null)]
    [InlineData("2027-02-30", null)]
    public void A_new_sprints_heard_start_is_a_day_or_the_first_monday_of_a_year_or_month(string heard, string? start) =>
        VoiceService.SaidStart(heard).ShouldBe(start is null ? null : DateOnly.Parse(start, CultureInfo.InvariantCulture));

    [Theory]
    [InlineData("create a new sprint for the customer portal")]
    [InlineData("nyt sprint fra 29. februar")]
    [InlineData("nyt sprint fra 0. marts")]
    [InlineData("create a new sprint starting 00 January")]
    public void A_new_sprint_with_words_the_reader_cannot_place_asks_the_model(string said)
    {
        var reading = ReadOn(said);

        var action = reading.Actions.ShouldHaveSingleItem(said);
        (action.Operation, action.Value).ShouldBe((ProposalOperation.CreateSprint, ""), said);
        reading.Unsure.ShouldBeTrue(said);
    }

    [Theory]
    [InlineData("kup tolv er færdig", "KUP-12 er færdig")]
    [InlineData("K C M fire", "KCM-4")]
    [InlineData("kup-3 og KUP 7", "KUP-3 og KUP-7")]
    [InlineData("k u p twelve", "KUP-12")]
    [InlineData("kup thirty one", "KUP-31")]
    [InlineData("kupro er fint", "kupro er fint")]
    public void Spoken_keys_become_keys(string heard, string normalized) =>
        VoiceReader.NormalizeKeys(heard, ["KUP", "KCM"]).ShouldBe(normalized);

    [Theory]
    [InlineData("kub 12 er færdig", "KUP-12 er færdig")]
    [InlineData("Flyt cup 33 til næste sprint", "Flyt KUP-33 til næste sprint")]
    [InlineData("Sæt Q12 i gang", "Sæt KUP-12 i gang")]
    [InlineData("KUB 7 tager ca. 3 timer", "KUP-7 tager ca. 3 timer")]
    [InlineData("Åbn KUP'en", "Åbn KUP'en")]
    [InlineData("Flyt det til Q3", "Flyt det til Q3")]
    [InlineData("give me a cup to go", "give me a cup to go")]
    [InlineData("kop 3 timer", "kop 3 timer")]
    [InlineData("estimér den til kun 3 timer", "estimér den til kun 3 timer")]
    [InlineData("giv den to timer", "giv den to timer")]
    [InlineData("go 3 steps back", "go 3 steps back")]
    [InlineData("Sprint 49", "Sprint 49")]
    public void Keys_heard_as_sound_alikes_become_keys(string heard, string normalized) =>
        VoiceReader.NormalizeKeys(heard, ["KUP", "KCM"]).ShouldBe(normalized);

    [Fact]
    public void A_sound_alike_of_two_keys_is_left_as_heard() =>
        VoiceReader.NormalizeKeys("kub 3 er færdig", ["KUP", "KOB"]).ShouldBe("kub 3 er færdig");

    [Theory]
    [InlineData("Opgave 12 er færdig", "KUP", "KUP-12 er færdig")]
    [InlineData("luk sagen nummer tre", "KUP", "luk KUP-3")]
    [InlineData("close task #12", "KUP", "close KUP-12")]
    [InlineData("issue twelve is done", "KUP", "KUP-12 is done")]
    [InlineData("Giv bug 4 til Søren", "KCM", "Giv KCM-4 til Søren")]
    [InlineData("Opgave 12 er færdig", null, "Opgave 12 er færdig")]
    [InlineData("opret en ny opgave 3 dage frem", "KUP", "opret en ny opgave 3 dage frem")]
    [InlineData("estimér opgaven 12 timer", "KUP", "estimér opgaven 12 timer")]
    [InlineData("opgave 3 dagen frem", "KUP", "opgave 3 dagen frem")]
    [InlineData("tjek sag 3 gange", "KUP", "tjek sag 3 gange")]
    [InlineData("I have 5 tasks 3 of them done", "KUP", "I have 5 tasks 3 of them done")]
    public void An_issue_number_said_with_a_noun_means_the_project_here(string heard, string? here, string normalized) =>
        VoiceReader.NormalizeKeys(heard, ["KUP", "KCM"], here).ShouldBe(normalized);
}
