using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Kupro.Api.Data;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Ai;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Sprints;
using Kupro.Api.Features.Users;
using Kupro.Api.Features.Voice;
using Kupro.Api.Features.Workspaces;
using Kupro.Cli;
using Kupro.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using CliApp = Kupro.Cli.Cli;

namespace Kupro.Tests.Features;

/// <summary>
/// Task 036: voice control. The fake speech seam hears whatever <see cref="RecordingSpeech.Next"/> says (10 s of audio,
/// 50 cents on Kupro's key); the fake interpreter reads with the keyword rules but reports a model's tokens. A one-seat
/// workspace has 100 cents of AI budget, shared with meetings, so two utterances spend it. Keys starting "revoked" are
/// refused by the vendor.
/// </summary>
[Collection(nameof(StorageTests))]
public sealed class VoiceTests(PostgresFixture postgres, StorageFixture storage)
    : ApiTestBase(postgres, Settings(storage)), IClassFixture<StorageFixture>
{
    private const string KuproKey = "kupro-key";

    /// <summary>Only the key ring: with snapshot storage too, this API's import job would fail other classes' import runs.</summary>
    private static Dictionary<string, string?> Settings(StorageFixture storage) => new(storage.Settings.Where(s => s.Key.StartsWith("KeyStorage:", StringComparison.Ordinal)))
    {
        ["MeetingAgent:Transcription:Endpoint"] = "https://speech.test/v1",
        ["MeetingAgent:Transcription:Model"] = "speech",
        ["MeetingAgent:Transcription:ApiKey"] = KuproKey,
        ["MeetingAgent:Transcription:EuroPerAudioMinute"] = "3",
        ["MeetingAgent:Extraction:Endpoint"] = "https://llm.test/v1",
        ["MeetingAgent:Extraction:Model"] = "llm",
        ["MeetingAgent:Extraction:ApiKey"] = KuproKey,
        ["MeetingAgent:Budget:HoursPerSeat"] = "1",
        ["MeetingAgent:Budget:EuroPerHour"] = "1",
        ["Voice:Reader"] = "Model",
    };

    private readonly RecordingSpeech _speech = new();
    private readonly FakeInterpreter _interpreter = new();
    private readonly RecordingEmail _email = new();
    private WebApplicationFactory<Program> _app = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _app = Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton<ISpeechToText>(_speech);
            s.AddSingleton<IVoiceInterpreter>(_interpreter);
            s.AddSingleton<IAiModels, FakeModels>();
            s.AddSingleton<IEmailSender>(_email);
        }));
    }

    public override async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await base.DisposeAsync();
    }

    [Fact]
    public async Task Move_to_next_sprint_shows_the_diff_changes_nothing_and_applies_and_undoes_through_the_issue_api()
    {
        var w = await WorkspaceAsync();

        var reading = await InterpretAsync(w, new VoiceInterpretRequest("move kup 1 to next sprint"));

        reading.Kind.ShouldBe(VoiceKind.Operations);
        reading.Extractor.ShouldBe(ExtractorKind.Model);
        reading.Text.ShouldBe("move KUP-1 to next sprint");
        var op = reading.Operations.ShouldHaveSingleItem();
        op.Operation.ShouldBe(ProposalOperation.Sprint);
        op.Issue!.Key.ShouldBe("KUP-1");
        op.Value.ShouldBe(w.Next.ToString());
        op.ValueDisplay.ShouldBe("Sprint 2");
        op.Before.ShouldBe("none");
        op.Held.ShouldBeEmpty();
        (await IssueAsync(w, "KUP-1")).SprintId.ShouldBeNull("interpreting changes nothing");

        (await PatchAsync(w, "KUP-1", op.Update!)).SprintId.ShouldBe(w.Next);
        (await PatchAsync(w, "KUP-1", op.Undo!)).SprintId.ShouldBeNull();
    }

    [Fact]
    public async Task Offline_first_calls_the_model_only_for_what_the_offline_reader_cannot_read()
    {
        var w = await WorkspaceAsync();
        await using var app = _app.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.Configure<VoiceOptions>(o => o.Reader = VoiceReaderMode.OfflineFirst)));
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = w.Client.DefaultRequestHeaders.Authorization;

        var offlineFirst = w with { Client = client };

        var clear = await InterpretAsync(offlineFirst, new VoiceInterpretRequest("move kup 1 to next sprint"));
        var unclear = await InterpretAsync(offlineFirst, new VoiceInterpretRequest("the customer portal thing should be someone else's"));

        clear.Kind.ShouldBe(VoiceKind.Operations);
        clear.Extractor.ShouldBe(ExtractorKind.Keyword);
        unclear.Extractor.ShouldBe(ExtractorKind.Model);
        _interpreter.Keys.Count.ShouldBe(1);
    }

    [Fact]
    public async Task This_one_is_the_issue_on_screen_in_english_and_danish()
    {
        var w = await WorkspaceAsync();

        var english = await InterpretAsync(w, new VoiceInterpretRequest("this is done", Issue: "KUP-2"));
        var danish = await InterpretAsync(w, new VoiceInterpretRequest("giv den her til Test", Issue: "KUP-2", Language: "da"));

        var done = english.Operations.ShouldHaveSingleItem();
        done.Issue!.Key.ShouldBe("KUP-2");
        done.Update!.State.ShouldBe(IssueState.Done);
        var assign = danish.Operations.ShouldHaveSingleItem();
        assign.Operation.ShouldBe(ProposalOperation.Assignee);
        assign.ValueDisplay.ShouldBe("Test User");
        _interpreter.Languages.ShouldContain("da");
    }

    [Fact]
    public async Task A_key_said_from_another_project_reaches_the_model_and_is_resolved()
    {
        var w = await WorkspaceAsync();
        await ReadAsync<ProjectResponse>(await w.Client.PostAsJsonAsync($"/api/v1/workspaces/{w.Slug}/projects",
            new CreateProjectRequest("KCM", "Kundeportal"), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<IssueDetail>(await w.Client.PostAsJsonAsync($"/api/v1/workspaces/{w.Slug}/issues",
            new CreateIssueRequest("KCM", "Migrér kundedata fra Jira", State: IssueState.Done), Json.Options, Ct), HttpStatusCode.Created);

        var reading = await InterpretAsync(w, new VoiceInterpretRequest("Markér KCM-1 som færdig.", Project: "KUP", Language: "da"));

        _interpreter.LastContext!.Issues.ShouldContain(i => i.Key == "KCM-1" && i.Title == "Migrér kundedata fra Jira");
        reading.Operations.ShouldHaveSingleItem().Issue!.Key.ShouldBe("KCM-1");
    }

    [Fact]
    public async Task A_clear_command_the_model_misses_is_still_read_by_the_keyword_rules()
    {
        var w = await WorkspaceAsync();
        _interpreter.Misses = true;

        var reading = await InterpretAsync(w, new VoiceInterpretRequest("Markér KUP-1 som færdig.", Language: "da"));

        reading.Kind.ShouldBe(VoiceKind.Operations);
        reading.Extractor.ShouldBe(ExtractorKind.Keyword);
        var op = reading.Operations.ShouldHaveSingleItem();
        op.Issue!.Key.ShouldBe("KUP-1");
        op.Update!.State.ShouldBe(IssueState.Done);
    }

    [Fact]
    public async Task A_slow_model_gives_way_to_the_offline_reading_within_the_voice_timeout()
    {
        var w = await WorkspaceAsync();
        await using var app = _app.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.Configure<VoiceOptions>(o => o.ModelTimeout = TimeSpan.FromMilliseconds(200))));
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = w.Client.DefaultRequestHeaders.Authorization;
        _interpreter.Delay = TimeSpan.FromSeconds(30);

        var started = Stopwatch.StartNew();
        var reading = await InterpretAsync(w with { Client = client }, new VoiceInterpretRequest("Markér KUP-1 som færdig.", Language: "da"));

        started.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(10));
        reading.Extractor.ShouldBe(ExtractorKind.Keyword);
        reading.Operations.ShouldHaveSingleItem().Update!.State.ShouldBe(IssueState.Done);
    }

    [Fact]
    public async Task Changes_that_must_wait_say_why()
    {
        var w = await WorkspaceAsync();

        var cancel = (await InterpretAsync(w, new VoiceInterpretRequest("cancel KUP-1"))).Operations.ShouldHaveSingleItem();
        var create = (await InterpretAsync(w, new VoiceInterpretRequest("create an issue for dark mode", Project: "KUP"))).Operations.ShouldHaveSingleItem();
        var vague = (await InterpretAsync(w, new VoiceInterpretRequest("the login is done"))).Operations.ShouldHaveSingleItem();

        cancel.Held.ShouldBe([VoiceHold.Destructive]);
        create.Held.ShouldBe([VoiceHold.CreateIssue]);
        create.Create.ShouldBe(new CreateIssueRequest("KUP", "Dark mode", State: IssueState.Todo));
        vague.NeedsIssue.ShouldBeTrue();
        vague.Candidates.Select(c => c.Key).Order().ShouldBe(["KUP-3", "KUP-4"]);
        vague.Held.ShouldContain(VoiceHold.Ambiguous);
        vague.Held.ShouldContain(VoiceHold.LowConfidence);
    }

    [Fact]
    public async Task A_filter_word_in_what_was_said_is_text()
    {
        var w = await WorkspaceAsync();
        await ReadAsync<IssueDetail>(await w.Client.PostAsJsonAsync($"/api/v1/workspaces/{w.Slug}/issues",
            new CreateIssueRequest("KUP", "Send the invoice due: Friday"), Json.Options, Ct), HttpStatusCode.Created);

        var op = (await InterpretAsync(w, new VoiceInterpretRequest("close invoice due: Friday"))).Operations.ShouldHaveSingleItem();

        op.Issue!.Title.ShouldBe("Send the invoice due: Friday");
    }

    [Fact]
    public async Task A_rename_shows_the_old_title_applies_without_waiting_and_undoes()
    {
        var w = await WorkspaceAsync();

        var op = (await InterpretAsync(w, new VoiceInterpretRequest("omdøb kup 1 til Flyt planen til næste sprint", Language: "da"))).Operations.ShouldHaveSingleItem();

        op.Operation.ShouldBe(ProposalOperation.Title);
        (op.Issue!.Key, op.BeforeDisplay, op.ValueDisplay).ShouldBe(("KUP-1", "Render delivery plan", "Flyt planen til næste sprint"));
        op.Held.ShouldBeEmpty("a sure rename follows the person's own switch (task 057 D4)");
        (await PatchAsync(w, "KUP-1", op.Update!)).Title.ShouldBe("Flyt planen til næste sprint");
        (await PatchAsync(w, "KUP-1", op.Undo!)).Title.ShouldBe("Render delivery plan");

        var same = await InterpretAsync(w, new VoiceInterpretRequest("rename KUP-1 to Render delivery plan"));
        (same.Operations.Count, same.Reason).ShouldBe((0, VoiceReason.Unchanged), "it is called that already");
        var missing = await InterpretAsync(w, new VoiceInterpretRequest("close KUP-999 and rename KUP-1 to Render delivery plan"));
        (missing.Operations.Count, missing.Reason).ShouldBe((0, VoiceReason.NotFound), "a change that failed outweighs one already made");
        var vague = (await InterpretAsync(w, new VoiceInterpretRequest("rename the login to Sign-in"))).Operations.ShouldHaveSingleItem();
        vague.Candidates.Select(c => c.Key).Order().ShouldBe(["KUP-3", "KUP-4"]);
        vague.Held.ShouldContain(VoiceHold.Ambiguous);
    }

    [Fact]
    public async Task A_new_sprint_follows_the_series_waits_for_a_tap_and_undoes_by_deleting_it()
    {
        var w = await WorkspaceAsync();
        var sprints = $"/api/v1/workspaces/{w.Slug}/sprints";

        var op = (await InterpretAsync(w, new VoiceInterpretRequest("lad os lave et nyt sprint for 2027", Project: "KUP", Language: "da")))
            .Operations.ShouldHaveSingleItem();

        op.Operation.ShouldBe(ProposalOperation.CreateSprint);
        (op.Value, op.CreateSprint).ShouldBe(("Sprint 3", new CreateSprintRequest("KUP", "Sprint 3", new(2027, 1, 4), new(2027, 1, 17))));
        op.Held.ShouldBe([VoiceHold.CreateSprint], "a new sprint always waits for a tap (D9)");
        (op.Issue, op.Update, op.Undo, op.Create).ShouldBe((null, null, null, null));
        (await GetAsync<List<SprintResponse>>(w.Client, sprints)).Count.ShouldBe(2, "interpreting changes nothing");

        var created = await ReadAsync<SprintResponse>(await w.Client.PostAsJsonAsync(sprints, op.CreateSprint, Json.Options, Ct), HttpStatusCode.Created);
        (await GetAsync<List<SprintResponse>>(w.Client, sprints)).Count.ShouldBe(3);
        (await w.Client.DeleteAsync($"{sprints}/{created.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await GetAsync<List<SprintResponse>>(w.Client, sprints)).Select(s => s.Name).ShouldBe(["Sprint 1", "Sprint 2"]);
    }

    [Fact]
    public async Task A_new_sprint_without_a_date_follows_the_last_one_and_needs_a_project()
    {
        var w = await WorkspaceAsync();
        var last = (await GetAsync<List<SprintResponse>>(w.Client, $"/api/v1/workspaces/{w.Slug}/sprints")).Max(s => s.EndDate);

        var sprint = (await InterpretAsync(w, new VoiceInterpretRequest("create a new sprint", Project: "KUP"))).Operations.ShouldHaveSingleItem().CreateSprint!;
        var nowhere = await InterpretAsync(w, new VoiceInterpretRequest("create a new sprint"));
        var elsewhere = await InterpretAsync(w, new VoiceInterpretRequest("create a new sprint", Issue: "KUP-1"));

        sprint.StartDate.ShouldBeInRange(last.AddDays(1), last.AddDays(3));
        sprint.StartDate.DayOfWeek.ShouldNotBeOneOf(DayOfWeek.Saturday, DayOfWeek.Sunday);
        (sprint.EndDate.DayNumber - sprint.StartDate.DayNumber).ShouldBe(13, "as long as the last sprint");
        (nowhere.Kind, nowhere.Reason).ShouldBe((VoiceKind.None, VoiceReason.ProjectNeeded));
        elsewhere.Operations.ShouldHaveSingleItem().CreateSprint!.Project.ShouldBe("KUP", "the issue on screen names the project");
    }

    [Fact]
    public async Task A_guest_cannot_rename_by_voice()
    {
        var w = await WorkspaceAsync();
        var gus = TestUser.New("Gus");
        var member = await ReadAsync<MemberResponse>(await w.Client.PostAsJsonAsync($"/api/v1/workspaces/{w.Slug}/members",
            new InviteMemberRequest(gus.Email, WorkspaceRole.Guest), Json.Options, Ct), HttpStatusCode.Created);
        var guest = _app.CreateClient();
        guest.DefaultRequestHeaders.Authorization = Factory.CreateUserClient(gus).DefaultRequestHeaders.Authorization;
        (await guest.PostAsync($"/api/v1/invites/{member.Id}/accept", null, Ct)).EnsureSuccessStatusCode();

        await ShouldBeProblemAsync(await guest.PostAsJsonAsync($"/api/v1/workspaces/{w.Slug}/voice/interpret",
            new VoiceInterpretRequest("rename KUP-1 to Mine"), Json.Options, Ct), HttpStatusCode.Forbidden, "insufficient_role");
        await ShouldBeProblemAsync(await guest.PatchAsJsonAsync($"/api/v1/workspaces/{w.Slug}/issues/KUP-1",
            new UpdateIssueRequest(Title: "Mine"), Json.Options, Ct), HttpStatusCode.Forbidden, "insufficient_role");
        (await IssueAsync(w, "KUP-1")).Title.ShouldBe("Render delivery plan");
    }

    [Fact]
    public async Task A_title_is_cut_at_the_limit_and_a_title_called_none_is_a_title()
    {
        var w = await WorkspaceAsync();

        var longest = (await InterpretAsync(w, new VoiceInterpretRequest("rename KUP-1 to " + new string('a', 600)))).Operations.ShouldHaveSingleItem();
        var none = (await InterpretAsync(w, new VoiceInterpretRequest("rename KUP-1 to none"))).Operations.ShouldHaveSingleItem();

        longest.Value.Length.ShouldBe(500);
        (await PatchAsync(w, "KUP-1", longest.Update!)).Title.Length.ShouldBe(500);
        (none.ValueDisplay, none.Update!.Title).ShouldBe(("none", "none"));
    }

    [Fact]
    public async Task Navigation_is_a_checked_target_in_this_workspace_only()
    {
        var w = await WorkspaceAsync();
        var other = await WorkspaceAsync("OTH");

        var open = await InterpretAsync(w, new VoiceInterpretRequest("åbn KUP-1", Language: "da"));
        var sprint = await InterpretAsync(w, new VoiceInterpretRequest("show next sprint", Project: "KUP"));
        var board = await InterpretAsync(w, new VoiceInterpretRequest("board for project Kupro"));
        var filtered = await InterpretAsync(w, new VoiceInterpretRequest("filter by Test", Project: "KUP"));
        var elsewhere = await InterpretAsync(other, new VoiceInterpretRequest("open KUP-1"));
        var otherBoard = await InterpretAsync(other, new VoiceInterpretRequest("board for project Kupro"));
        var missing = await InterpretAsync(w, new VoiceInterpretRequest("open KUP-999"));

        open.Navigate.ShouldBe(new VoiceTarget(VoiceView.Issue, "KUP-1", null, null, null, null));
        sprint.Navigate!.View.ShouldBe(VoiceView.Sprints);
        sprint.Navigate.Sprint.ShouldBe(w.Next);
        board.Navigate.ShouldBe(new VoiceTarget(VoiceView.Board, null, "KUP", null, null, null));
        filtered.Navigate!.Assignee!.Name.ShouldBe("Test User");
        elsewhere.Kind.ShouldBe(VoiceKind.None);
        elsewhere.Reason.ShouldBe(VoiceReason.NotFound);
        otherBoard.Reason.ShouldBe(VoiceReason.NotFound);
        missing.Reason.ShouldBe(VoiceReason.NotFound);
    }

    [Fact]
    public async Task Pages_open_only_for_those_who_may_see_them()
    {
        var w = await WorkspaceAsync();
        var mia = TestUser.New("Mia");
        var invited = await ReadAsync<MemberResponse>(await w.Client.PostAsJsonAsync($"/api/v1/workspaces/{w.Slug}/members",
            new InviteMemberRequest(mia.Email, WorkspaceRole.Member), Json.Options, Ct), HttpStatusCode.Created);
        var client = _app.CreateClient();
        client.DefaultRequestHeaders.Authorization = Factory.CreateUserClient(mia).DefaultRequestHeaders.Authorization;
        (await client.PostAsync($"/api/v1/invites/{invited.Id}/accept", null, Ct)).EnsureSuccessStatusCode();
        var member = w with { Client = client };

        async Task<(VoiceView?, VoiceReason?)> Said(Ws who, string text)
        {
            var reading = await InterpretAsync(who, new VoiceInterpretRequest(text));
            return (reading.Navigate?.View, reading.Reason);
        }

        (await Said(w, "open settings")).ShouldBe((VoiceView.Settings, null));
        (await Said(w, "go to imports")).ShouldBe((VoiceView.Imports, null));
        (await Said(w, "how do I import a project?")).ShouldBe((VoiceView.NewImport, null));
        (await Said(member, "open settings")).ShouldBe((VoiceView.Members, null), "the app's Settings link opens Members for a Member");
        (await Said(member, "go to imports")).ShouldBe((null, VoiceReason.OwnersOnly));
        (await Said(member, "how do I import a project?")).ShouldBe((null, VoiceReason.OwnersOnly));
        (await Said(member, "open the AI settings")).ShouldBe((VoiceView.AiSettings, null));
        (await Said(member, "create a new project")).ShouldBe((VoiceView.NewProject, null));

        (await Said(w, "show my time")).ShouldBe((null, VoiceReason.TimeOff));
        (await Said(member, "show the team time")).ShouldBe((null, VoiceReason.OwnersOnly));
        (await w.Client.PatchAsJsonAsync($"/api/v1/workspaces/{w.Slug}", new UpdateWorkspaceRequest(TimeRegistration: true), Json.Options, Ct)).EnsureSuccessStatusCode();
        (await Said(w, "show the team time")).ShouldBe((VoiceView.TeamTime, null));
        (await Said(member, "show my time")).ShouldBe((VoiceView.Time, null));
        (await Said(member, "show the team time")).ShouldBe((null, VoiceReason.OwnersOnly));
    }

    [Fact]
    public async Task Audio_draws_on_the_shared_budget_and_stops_at_it_while_text_falls_back_to_keywords()
    {
        var w = await WorkspaceAsync();
        _speech.Next = "move KUP-1 to next sprint";

        (await AudioAsync(w)).Operations.ShouldHaveSingleItem();
        (await AudioAsync(w)).Operations.ShouldHaveSingleItem();
        await ShouldBeProblemAsync(await PostAudioAsync(w, "interpret/audio"), HttpStatusCode.Conflict, "ai_budget_spent");
        await ShouldBeProblemAsync(await PostAudioAsync(w, "transcribe"), HttpStatusCode.Conflict, "ai_budget_spent");
        var calls = _interpreter.Keys.Count;
        var typed = await InterpretAsync(w, new VoiceInterpretRequest("move KUP-1 to next sprint"));

        typed.Extractor.ShouldBe(ExtractorKind.Keyword);
        typed.BudgetSpent.ShouldBeTrue();
        typed.Operations.ShouldHaveSingleItem();
        _interpreter.Keys.Count.ShouldBe(calls, "no model call once the budget is spent");
        (await GetAsync<MeetingSettingsResponse>(w.Client, $"/api/v1/workspaces/{w.Slug}/meeting-settings")).Usage!.Spent
            .ShouldBeTrue("meetings and voice share one budget");
        var rows = await UsageAsync(w.Slug);
        rows.Single(r => r.Feature == AiFeature.Voice).AudioSeconds.ShouldBe(20);
        rows.Single(r => r.Feature == AiFeature.Meetings).CostCents.ShouldBe(0, "the meetings row only carries the warnings");
    }

    [Fact]
    public async Task Voice_spending_the_budget_warns_billing_once_although_the_month_has_two_usage_rows()
    {
        // Regression: with a meetings row and a voice row, the warning claim matched both rows and no email went out.
        var w = await WorkspaceAsync();
        _speech.Next = "open KUP-1";

        await AudioAsync(w);
        _email.BudgetWarnings().ShouldBeEmpty("50 of 100 cents");
        await AudioAsync(w);
        await ShouldBeProblemAsync(await PostAudioAsync(w, "interpret/audio"), HttpStatusCode.Conflict, "ai_budget_spent");

        _email.BudgetWarnings().ShouldHaveSingleItem().Subject.ShouldContain("used up");
    }

    [Fact]
    public async Task An_own_key_has_no_limit_and_a_refused_one_stops_the_microphone_without_borrowing_kupros_key()
    {
        var w = await WorkspaceAsync();
        _speech.Next = "open KUP-1";
        await AddConnectionAsync(w, "scw-voice-0001");

        for (var i = 0; i < 4; i++)
        {
            (await AudioAsync(w)).Kind.ShouldBe(VoiceKind.Navigate);
        }

        _speech.Keys.Count(k => k == "scw-voice-0001").ShouldBe(4);
        (await UsageAsync(w.Slug)).Single(r => r.PaidBy == AiPaidBy.Workspace && r.Feature == AiFeature.Voice).AudioSeconds.ShouldBe(40);

        var v = await WorkspaceAsync();
        await AddConnectionAsync(v, "revoked-voice-0002");
        var kupro = _speech.Keys.Count(k => k == KuproKey) + _interpreter.Keys.Count(k => k == KuproKey);

        await ShouldBeProblemAsync(await PostAudioAsync(v, "interpret/audio"), HttpStatusCode.Conflict, "ai_connection_rejected");
        await ShouldBeProblemAsync(await PostAudioAsync(v, "transcribe"), HttpStatusCode.Conflict, "ai_connection_rejected");
        var typed = await InterpretAsync(v, new VoiceInterpretRequest("KUP-1 is done"));

        typed.Extractor.ShouldBe(ExtractorKind.Keyword);
        typed.Operations.ShouldHaveSingleItem();
        (_speech.Keys.Count(k => k == KuproKey) + _interpreter.Keys.Count(k => k == KuproKey)).ShouldBe(kupro);
    }

    [Fact]
    public async Task Kupros_own_key_refused_turns_the_microphone_off_with_a_clear_error_not_a_500()
    {
        var w = await WorkspaceAsync();
        _speech.Down = true;

        await ShouldBeProblemAsync(await PostAudioAsync(w, "interpret/audio"), HttpStatusCode.ServiceUnavailable, "transcription_unavailable");
        await ShouldBeProblemAsync(await PostAudioAsync(w, "transcribe"), HttpStatusCode.ServiceUnavailable, "transcription_unavailable");
        (await UsageAsync(w.Slug)).ShouldNotContain(r => r.Feature == AiFeature.Voice && r.AudioSeconds > 0, "nothing heard, nothing metered");
    }

    [Fact]
    public async Task Dictation_inserts_the_words_as_said_and_tidy_up_only_fixes_spelling_and_punctuation()
    {
        var w = await WorkspaceAsync();
        // Three utterances: more than Kupro's budget here, so on the workspace's own key.
        await AddConnectionAsync(w, "scw-dictation-0003");
        _speech.Next = "the login page brakes on safari";

        _interpreter.Tidied = "The login page breaks on Safari.";
        var tidy = await TranscribeAsync(w, tidy: true);
        _interpreter.Tidied = "The sign-in screen fails in Safari.";
        var rewritten = await TranscribeAsync(w, tidy: true);
        var plain = await TranscribeAsync(w, tidy: false);

        tidy.ShouldBe(new VoiceTranscription("the login page brakes on safari", "The login page breaks on Safari."));
        rewritten.Tidied.ShouldBeNull("a suggestion that changes words is dropped");
        plain.Tidied.ShouldBeNull();
    }

    [Fact]
    public async Task Nothing_about_an_utterance_outlives_the_request()
    {
        var w = await WorkspaceAsync();
        _speech.Next = "comment on KUP-1: secret launch date";
        var before = await CountsAsync(w.Slug);

        (await AudioAsync(w)).Operations.ShouldHaveSingleItem().Value.ShouldBe("secret launch date");
        await TranscribeAsync(w, tidy: false);

        (await CountsAsync(w.Slug)).ShouldBe(before, "no transcript, proposal, comment or activity is stored");
    }

    [Fact]
    public async Task The_voice_button_is_a_personal_preference_set_over_the_api_and_the_cli()
    {
        var w = await WorkspaceAsync();
        var me = await GetAsync<MeResponse>(w.Client, "/api/v1/me");
        me.VoiceButton.ShouldBe(VoiceButton.TopBar);
        me.VoiceAutoApply.ShouldBeFalse();

        var thumb = await ReadAsync<MeResponse>(await w.Client.PatchAsJsonAsync("/api/v1/me",
            new UpdateMeRequest(VoiceButton: VoiceButton.Thumb, VoiceAutoApply: true), Json.Options, Ct));
        thumb.VoiceButton.ShouldBe(VoiceButton.Thumb);
        thumb.VoiceAutoApply.ShouldBeTrue();
        thumb.Locale.ShouldBe(me.Locale, "other fields are left alone");

        var token = await NewTokenAsync(w.Client, new Kupro.Api.Features.Tokens.CreateApiTokenRequest("cli", Kupro.Api.Features.Tokens.ApiTokenKind.Personal));
        var (exit, _, error) = await CliAsync(token.Secret, w.Slug, null, "me", "update", "--voice-button", "top-bar");
        exit.ShouldBe(0, error);
        (await GetAsync<MeResponse>(w.Client, "/api/v1/me")).VoiceButton.ShouldBe(VoiceButton.TopBar);
    }

    [Fact]
    public async Task The_first_run_question_is_asked_until_answered_and_can_be_shown_again()
    {
        var w = await WorkspaceAsync();
        (await GetAsync<MeResponse>(w.Client, "/api/v1/me")).Onboarded.ShouldBeFalse("a new person sees it (task 037)");

        var answered = await ReadAsync<MeResponse>(await w.Client.PatchAsJsonAsync("/api/v1/me",
            new UpdateMeRequest(VoiceButton: VoiceButton.Thumb, Onboarded: true), Json.Options, Ct));
        (answered.Onboarded, answered.VoiceButton).ShouldBe((true, VoiceButton.Thumb));
        // Another profile change leaves it answered.
        (await ReadAsync<MeResponse>(await w.Client.PatchAsJsonAsync("/api/v1/me",
            new UpdateMeRequest(VoiceAutoApply: true), Json.Options, Ct))).Onboarded.ShouldBeTrue();

        (await ReadAsync<MeResponse>(await w.Client.PatchAsJsonAsync("/api/v1/me",
            new UpdateMeRequest(Onboarded: false), Json.Options, Ct))).Onboarded.ShouldBeFalse();
    }

    [Fact]
    public async Task Kupro_say_shows_the_change_asks_and_applies_it()
    {
        var w = await WorkspaceAsync();
        var token = await NewTokenAsync(w.Client, new Kupro.Api.Features.Tokens.CreateApiTokenRequest("cli", Kupro.Api.Features.Tokens.ApiTokenKind.Personal));

        var (declined, shown, _) = await CliAsync(token.Secret, w.Slug, new StringReader("n\n"), "say", "move", "KUP-1", "to", "next", "sprint");
        declined.ShouldBe(0);
        shown.ShouldContain("Sprint 2");
        shown.ShouldContain("Nothing changed.");
        (await IssueAsync(w, "KUP-1")).SprintId.ShouldBeNull();

        var (exit, output, error) = await CliAsync(token.Secret, w.Slug, new StringReader("y\n"), "say", "move KUP-1 to next sprint");
        exit.ShouldBe(0, error);
        output.ShouldContain("Applied.");
        (await IssueAsync(w, "KUP-1")).SprintId.ShouldBe(w.Next);

        var (yes, _, yesError) = await CliAsync(token.Secret, w.Slug, null, "say", "--yes", "comment on KUP-1: shipped behind a flag");
        yes.ShouldBe(0, yesError);
        var feed = await w.Client.GetStringAsync($"/api/v1/workspaces/{w.Slug}/issues/KUP-1/activity", Ct);
        feed.ShouldContain("shipped behind a flag");

        var (renamed, rename, renameError) = await CliAsync(token.Secret, w.Slug, null, "say", "--yes", "rename KUP-1 to Plan rendering");
        renamed.ShouldBe(0, renameError);
        rename.ShouldContain("Render delivery plan");
        (await IssueAsync(w, "KUP-1")).Title.ShouldBe("Plan rendering");
    }

    [Fact]
    public async Task Not_understood_offers_what_it_came_close_to_with_this_workspace_s_keys()
    {
        var w = await WorkspaceAsync();
        var token = await NewTokenAsync(w.Client, new Kupro.Api.Features.Tokens.CreateApiTokenRequest("cli", Kupro.Api.Features.Tokens.ApiTokenKind.Personal));

        var close = await InterpretAsync(w, new VoiceInterpretRequest("markér den som fædig", Issue: "KUP-2", Language: "da"));
        var chat = await InterpretAsync(w, new VoiceInterpretRequest("we had lunch in the canteen", Issue: "KUP-2", Language: "en"));
        var page = await InterpretAsync(w, new VoiceInterpretRequest("open setings", Language: "en"));
        var found = await InterpretAsync(w, new VoiceInterpretRequest("move KUP-99 to next sprint", Language: "en"));

        (close.Kind, close.Reason).ShouldBe((VoiceKind.None, VoiceReason.NotUnderstood));
        close.Suggestion.ShouldBe("markér KUP-2 som færdig");
        chat.Suggestion.ShouldBeNull();
        chat.Examples.ShouldBe(["mark KUP-2 as done", "open KUP-2"]);
        page.Suggestion.ShouldBe("open settings");
        (found.Reason, found.Suggestion, found.Examples.Count).ShouldBe((VoiceReason.NotFound, null, 0), "only what isn't understood gets examples");

        // The suggestion is a command that works.
        var followed = await InterpretAsync(w, new VoiceInterpretRequest(close.Suggestion!, Issue: "KUP-2", Language: "da"));
        followed.Operations.ShouldHaveSingleItem().Update!.State.ShouldBe(IssueState.Done);

        var (exit, output, error) = await CliAsync(token.Secret, w.Slug, null, "say", "markér den som fædig", "--issue", "KUP-2", "--language", "da");
        exit.ShouldBe(0, error);
        output.ShouldContain("Did you mean \"markér KUP-2 som færdig\"?");
    }

    [Fact]
    public async Task Kupro_say_creates_a_sprint()
    {
        var w = await WorkspaceAsync();
        var token = await NewTokenAsync(w.Client, new Kupro.Api.Features.Tokens.CreateApiTokenRequest("cli", Kupro.Api.Features.Tokens.ApiTokenKind.Personal));

        var (exit, output, error) = await CliAsync(token.Secret, w.Slug, null, "say", "--yes", "--project", "KUP", "create a new sprint for 2027");

        exit.ShouldBe(0, error);
        output.ShouldContain("new");
        (await GetAsync<List<SprintResponse>>(w.Client, $"/api/v1/workspaces/{w.Slug}/sprints")).Select(s => s.Name).ShouldContain("Sprint 3");
    }

    [Fact]
    public async Task A_change_by_voice_quotes_what_was_said_in_the_activity_feed()
    {
        var w = await WorkspaceAsync();
        async Task UpdateAsync(string? client, string said, IssueState state)
        {
            using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/workspaces/{w.Slug}/issues/KUP-1")
            {
                Content = JsonContent.Create(new UpdateIssueRequest(State: state), options: Json.Options),
            };
            if (client is not null)
            {
                request.Headers.Add("X-Kupro-Client", client);
            }

            request.Headers.Add("X-Kupro-Said", Uri.EscapeDataString(said));
            (await w.Client.SendAsync(request, Ct)).EnsureSuccessStatusCode();
        }

        await UpdateAsync("voice", "  Sæt KUP-1 i gang  ", IssueState.InProgress);
        await UpdateAsync(null, "not by voice", IssueState.InReview);

        var feed = await GetAsync<List<FeedItem>>(w.Client, $"/api/v1/workspaces/{w.Slug}/issues/KUP-1/activity");
        var voice = feed.Single(f => f.Changes.Any(c => c.Field == "state" && c.To == "inProgress"));
        voice.Via.ShouldBe(Surface.Voice);
        voice.Said.ShouldBe("Sæt KUP-1 i gang");
        feed.Single(f => f.Changes.Any(c => c.Field == "state" && c.To == "inReview")).Said
            .ShouldBeNull("only a change made by voice carries what was said");
    }

    [Fact]
    public async Task The_speakers_own_voice_changes_of_the_last_minutes_reach_the_model_as_recent()
    {
        var w = await WorkspaceAsync();
        using (var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/workspaces/{w.Slug}/issues/KUP-1")
        {
            Content = JsonContent.Create(new UpdateIssueRequest(State: IssueState.InProgress), options: Json.Options),
        })
        {
            request.Headers.Add("X-Kupro-Client", "voice");
            request.Headers.Add("X-Kupro-Said", Uri.EscapeDataString("Sæt KUP-1 i gang"));
            (await w.Client.SendAsync(request, Ct)).EnsureSuccessStatusCode();
        }

        await PatchAsync(w, "KUP-2", new UpdateIssueRequest(State: IssueState.InReview));

        await InterpretAsync(w, new VoiceInterpretRequest("giv den også til Test", Language: "da"));

        var recent = _interpreter.LastContext!.Recent.ShouldNotBeNull().ShouldHaveSingleItem("a change not made by voice isn't recent");
        recent.ShouldBe(new RecentChange("Sæt KUP-1 i gang", "KUP-1", "updated: state"));
    }

    [Fact]
    public async Task A_voice_change_that_was_undone_is_no_longer_recent()
    {
        var w = await WorkspaceAsync();
        async Task VoicePatchAsync(IssueState state, string? said)
        {
            using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/workspaces/{w.Slug}/issues/KUP-1")
            {
                Content = JsonContent.Create(new UpdateIssueRequest(State: state), options: Json.Options),
            };
            request.Headers.Add("X-Kupro-Client", "voice");
            if (said is not null)
            {
                request.Headers.Add("X-Kupro-Said", Uri.EscapeDataString(said));
            }

            (await w.Client.SendAsync(request, Ct)).EnsureSuccessStatusCode();
        }

        await VoicePatchAsync(IssueState.InProgress, "Sæt KUP-1 i gang");
        // The browser's Undo: by voice, without the words.
        await VoicePatchAsync(IssueState.Todo, null);

        await InterpretAsync(w, new VoiceInterpretRequest("giv den også til Test", Language: "da"));

        _interpreter.LastContext!.Recent.ShouldBeNull("the speaker took that change back");
    }

    [Fact]
    public async Task The_transcription_hint_sends_project_keys_and_names_only_when_switched_on_and_never_for_dictation()
    {
        var w = await WorkspaceAsync();
        _speech.Next = "open KUP-1";

        await AudioAsync(w);
        await using var app = _app.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.Configure<VoiceOptions>(o => o.TranscriptionHint = true)));
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = w.Client.DefaultRequestHeaders.Authorization;
        await AudioAsync(w with { Client = client });
        // A second workspace: the two utterances above spent the first one's AI budget.
        var dictation = await WorkspaceAsync();
        var dictationClient = app.CreateClient();
        dictationClient.DefaultRequestHeaders.Authorization = dictation.Client.DefaultRequestHeaders.Authorization;
        await TranscribeAsync(dictation with { Client = dictationClient }, tidy: false);

        _speech.Hints.Count.ShouldBe(3);
        _speech.Hints[0].ShouldBeNull("off by default until the recordings show it helps");
        _speech.Hints[1].ShouldBe("KUP, Test User");
        _speech.Hints[2].ShouldBeNull("a dictated lone name would read as the hint echoed and be dropped");
    }

    [Theory]
    [InlineData("Smith, Anna")]
    [InlineData("Anna Larsen")]
    public void The_transcription_hint_is_cut_between_entries_never_inside_a_name(string last)
    {
        var first = new string('a', 590);

        VoiceService.Hint([first, last]).ShouldBe(first, "the second name would pass 600 characters, so all of it goes");
        VoiceService.Hint(["KUP", last]).ShouldBe($"KUP, {last}");
        VoiceService.Hint([]).ShouldBeNull();
    }

    // ---------------------------------------------------------------- helpers

    private sealed record Ws(HttpClient Client, string Slug, Guid Next);

    private async Task<Ws> WorkspaceAsync(string key = "KUP")
    {
        var (owner, workspace, _) = await NewWorkspaceAsync();
        var client = _app.CreateClient();
        client.DefaultRequestHeaders.Authorization = owner.DefaultRequestHeaders.Authorization;
        var url = $"/api/v1/workspaces/{workspace.Slug}";
        await ReadAsync<ProjectResponse>(await client.PostAsJsonAsync($"{url}/projects", new CreateProjectRequest(key, "Kupro" + (key == "KUP" ? "" : " other")), Json.Options, Ct),
            HttpStatusCode.Created);
        foreach (var title in new[] { "Render delivery plan", "Dark mode for the board", "Login fails on Safari", "Login button is blue" })
        {
            await ReadAsync<IssueDetail>(await client.PostAsJsonAsync($"{url}/issues", new CreateIssueRequest(key, title, State: IssueState.Todo), Json.Options, Ct),
                HttpStatusCode.Created);
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var current = await ReadAsync<SprintResponse>(await client.PostAsJsonAsync($"{url}/sprints",
            new CreateSprintRequest(key, "Sprint 1", today, today.AddDays(13)), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<SprintResponse>(await client.PostAsync($"{url}/sprints/{current.Id}/start", null, Ct));
        var next = await ReadAsync<SprintResponse>(await client.PostAsJsonAsync($"{url}/sprints",
            new CreateSprintRequest(key, "Sprint 2", today.AddDays(14), today.AddDays(27)), Json.Options, Ct), HttpStatusCode.Created);
        return new Ws(client, workspace.Slug, next.Id);
    }

    private static async Task<VoiceInterpretation> InterpretAsync(Ws w, VoiceInterpretRequest request) =>
        await ReadAsync<VoiceInterpretation>(await w.Client.PostAsJsonAsync($"/api/v1/workspaces/{w.Slug}/voice/interpret", request, Json.Options, Ct));

    private static Task<HttpResponseMessage> PostAudioAsync(Ws w, string path, string query = "")
    {
        var body = new ByteArrayContent(new byte[64]);
        body.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        return w.Client.PostAsync($"/api/v1/workspaces/{w.Slug}/voice/{path}{query}", body, Ct);
    }

    private static async Task<VoiceInterpretation> AudioAsync(Ws w) => await ReadAsync<VoiceInterpretation>(await PostAudioAsync(w, "interpret/audio"));

    private static async Task<VoiceTranscription> TranscribeAsync(Ws w, bool tidy) =>
        await ReadAsync<VoiceTranscription>(await PostAudioAsync(w, "transcribe", tidy ? "?tidy=true" : ""));

    private static Task<IssueDetail> IssueAsync(Ws w, string key) => GetAsync<IssueDetail>(w.Client, $"/api/v1/workspaces/{w.Slug}/issues/{key}");

    private static async Task<IssueDetail> PatchAsync(Ws w, string key, UpdateIssueRequest change) =>
        await ReadAsync<IssueDetail>(await w.Client.PatchAsJsonAsync($"/api/v1/workspaces/{w.Slug}/issues/{key}", change, Json.Options, Ct));

    private static async Task AddConnectionAsync(Ws w, string key) =>
        await ReadAsync<AiConnectionResponse>(await w.Client.PostAsJsonAsync($"/api/v1/workspaces/{w.Slug}/ai/connections",
            new AddAiConnectionRequest(AiProviders.ScalewayId, key, UseFor: [AiCapability.Transcription, AiCapability.VoiceCommands]), Json.Options, Ct),
            HttpStatusCode.Created);

    private async Task<List<MeetingUsage>> UsageAsync(string slug)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>().CreateDbContextAsync(Ct);
        // No request workspace in a test: read past the tenant filter, matching on the slug.
        return await db.MeetingUsage.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking()
            .Where(u => db.Workspaces.Any(x => x.Id == u.WorkspaceId && x.Slug == slug)).ToListAsync(Ct);
    }

    private async Task<(int Segments, int Proposals, int Comments, int Activity)> CountsAsync(string slug)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>().CreateDbContextAsync(Ct);
        // No request workspace in a test: read past the tenant filter, matching on the slug.
        var id = await db.Workspaces.Where(x => x.Slug == slug).Select(x => x.Id).SingleAsync(Ct);
        return (
            await db.TranscriptSegments.IgnoreQueryFilters([KuproDbContext.TenantFilter]).CountAsync(t => t.WorkspaceId == id, Ct),
            await db.MeetingProposals.IgnoreQueryFilters([KuproDbContext.TenantFilter]).CountAsync(p => p.WorkspaceId == id, Ct),
            await db.Comments.IgnoreQueryFilters([KuproDbContext.TenantFilter]).CountAsync(c => c.WorkspaceId == id, Ct),
            await db.Activity.IgnoreQueryFilters([KuproDbContext.TenantFilter]).CountAsync(a => a.WorkspaceId == id, Ct));
    }

    private async Task<(int Exit, string Out, string Error)> CliAsync(string token, string ws, TextReader? stdin, params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var config = new CliConfig { InMemory = true, Url = "http://localhost", Token = token, Workspace = ws };
        CliApp.Runtime.Value = new CliRuntime(config, stdout, stderr, _app.Server.CreateHandler(), false, stdin);
        var exit = await CliApp.BuildRoot().Parse(args)
            .InvokeAsync(new System.CommandLine.InvocationConfiguration { Error = stderr, Output = stdout }, Ct);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private static HttpRequestException Refused() => new("401 Unauthorized", null, HttpStatusCode.Unauthorized);

    private sealed class RecordingEmail : IEmailSender
    {
        private readonly ConcurrentQueue<EmailMessage> _sent = new();

        public List<EmailMessage> BudgetWarnings() => [.. _sent.Where(m => m.Subject.Contains("meeting hours", StringComparison.Ordinal))];

        public Task SendAsync(EmailMessage message, CancellationToken ct)
        {
            _sent.Enqueue(message);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingSpeech : ISpeechToText
    {
        private readonly ConcurrentQueue<string> _keys = new();
        private readonly ConcurrentQueue<string?> _hints = new();

        public string Next { get; set; } = "";

        /// <summary>The vendor refuses every key, Kupro's included.</summary>
        public bool Down { get; set; }

        public List<string> Keys => [.. _keys];
        public List<string?> Hints => [.. _hints];

        public Task<Transcription> TranscribeAsync(Stream wav, string language, string? hint, ModelRoute route, CancellationToken ct)
        {
            if (Down || route.ApiKey!.StartsWith("revoked", StringComparison.Ordinal))
            {
                throw Refused();
            }

            _keys.Enqueue(route.ApiKey);
            _hints.Enqueue(hint);
            return Task.FromResult(new Transcription(Next, 10));
        }
    }

    /// <summary>The keyword rules with a model's metered usage, recording which key and language each call used.</summary>
    private sealed class FakeInterpreter : IVoiceInterpreter
    {
        private static readonly KeywordVoiceInterpreter Keywords = new();
        private readonly ConcurrentQueue<(string Key, string Language)> _calls = new();

        public string Tidied { get; set; } = "";

        /// <summary>The model reads nothing, as a real one sometimes does with a clear command.</summary>
        public bool Misses { get; set; }

        public List<string> Keys => [.. _calls.Select(c => c.Key)];
        public List<string> Languages => [.. _calls.Select(c => c.Language)];

        /// <summary>How long the model takes to answer: a slow provider.</summary>
        public TimeSpan Delay { get; set; }

        public VoiceContext? LastContext { get; private set; }

        public async Task<VoiceReading> InterpretAsync(VoiceContext context, ModelRoute route, CancellationToken ct)
        {
            Record(route, context.Language);
            LastContext = context;
            await Task.Delay(Delay, ct);
            return Misses
                ? new VoiceReading(VoiceKind.None, [], null, new ModelUsage(800, 0, 60))
                : (await Keywords.InterpretAsync(context, ct)) with { Usage = new ModelUsage(800, 0, 60) };
        }

        public Task<TidyResult> TidyAsync(string text, string language, ModelRoute route, CancellationToken ct)
        {
            Record(route, language);
            return Task.FromResult(new TidyResult(Tidied, new ModelUsage(100, 0, 20)));
        }

        private void Record(ModelRoute route, string language)
        {
            if (route.ApiKey!.StartsWith("revoked", StringComparison.Ordinal))
            {
                throw Refused();
            }

            _calls.Enqueue((route.ApiKey, language));
        }
    }

    private sealed class FakeModels : IAiModels
    {
        public Task<IReadOnlyList<string>> ListAsync(string baseUrl, string key, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>(["whisper-large-v3", "deepseek-v4.1-flash"]);
    }
}
