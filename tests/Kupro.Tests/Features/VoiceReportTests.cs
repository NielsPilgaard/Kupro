using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kupro.Api.Data;
using Kupro.Api.Features.Attachments;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Operators;
using Kupro.Api.Features.Tokens;
using Kupro.Api.Features.Voice;
using Kupro.Api.Features.Voice.Reports;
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
/// Task 059: a person sends Kupro one failed voice command, after a yes to that one. Everything is the person's own, only
/// operators listen, and it is all gone within 30 days. The container is this class's own, so every object in it is a
/// report's; the rows are told apart by id, because the retention job reads every workspace's.
/// </summary>
[Collection(nameof(StorageTests))]
public sealed class VoiceReportTests(PostgresFixture postgres, StorageFixture storage)
    : ApiTestBase(postgres, Settings(storage)), IClassFixture<StorageFixture>
{
    private const string OperatorEmail = "operator-voice@kupro.test";
    private const string Secret = "flyt lønsamtalen med Birgitte til fredag";
    private const string Mine = "/api/v1/me/voice-reports";
    private const string Review = "/api/v1/operator/voice-reports";

    private static Dictionary<string, string?> Settings(StorageFixture storage) => new(storage.Settings)
    {
        ["VoiceReports:Enabled"] = "true",
        ["Beta:OperatorEmail"] = OperatorEmail,
    };

    /// <summary>Unescaped, so a name with æ, ø or å is found in stored JSON.</summary>
    private static readonly JsonSerializerOptions Readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly TestClock _clock = new();
    private readonly RecordingEmail _email = new();
    private WebApplicationFactory<Program> _app = null!;
    private TestUser _olga = null!;
    private string _operatorToken = null!;
    private HttpClient _operator = null!;
    private HttpClient _anna = null!;
    private TestUser _annaUser = null!;
    private WorkspaceSummary _workspace = null!;
    private string Ws => $"/api/v1/workspaces/{_workspace.Slug}";

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _app = Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton<TimeProvider>(_clock);
            s.AddSingleton<IEmailSender>(_email);
        }));
        _olga = TestUser.New("Olga Operator");
        _operatorToken = KuproApiFactory.CreateJwt(_olga, realmRoles: ["kupro-operator"]);
        _operator = Client(_operatorToken);
        (_, _workspace, _annaUser) = await NewWorkspaceAsync();
        _anna = Client(KuproApiFactory.CreateJwt(_annaUser));
    }

    public override async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await base.DisposeAsync();
    }

    // ---------------------------------------------------------------- the person

    [Fact]
    public async Task The_person_sends_plays_and_deletes_a_report_and_only_the_consent_stays()
    {
        var wav = Utterance(1.5);
        var sent = await SendAsync(Request(audio: wav));
        sent.Workspace.ShouldBe(_workspace.Slug);
        sent.AudioSeconds.ShouldBe(1.5);
        sent.DeletesBy.ShouldBe(sent.SentAt.AddDays(30));

        (await GetAsync<MyVoiceReportPage>(_anna, Mine)).Items.ShouldHaveSingleItem().ShouldBe(sent);
        var detail = await GetAsync<MyVoiceReportDetail>(_anna, $"{Mine}/{sent.Id}");
        detail.Content!.Transcript.ShouldBe(Secret);
        detail.Content.Note.ShouldBe("Jeg mente KUP-3");
        using var played = await _anna.GetAsync($"{Mine}/{sent.Id}/audio", Ct);
        played.Content.Headers.ContentType!.MediaType.ShouldBe("audio/wav");
        played.Headers.CacheControl!.NoStore.ShouldBeTrue();
        (await played.Content.ReadAsByteArrayAsync(Ct)).ShouldBe(wav);

        (await _anna.DeleteAsync($"{Mine}/{sent.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await GetAsync<MyVoiceReportPage>(_anna, Mine)).Items.ShouldBeEmpty();
        (await ObjectsAsync(sent.Id)).ShouldBeEmpty();
        var consent = (await ConsentAsync(sent.Id))!;
        consent.DeletedBy.ShouldBe(VoiceReportDeletion.Person);
        consent.DeletedAt.ShouldBe(_clock.Now);
        consent.TextVersion.ShouldBe(1);
        consent.TextLanguage.ShouldBe("da");
    }

    /// <summary>Database backups outlive the 30 days, so the words must never get there (D10): not through a retry key either.</summary>
    [Fact]
    public async Task What_was_said_is_never_in_the_database()
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"{Ws}/voice/reports") { Content = JsonContent.Create(Request(), options: Json.Options) };
        var keys = new[] { Guid.NewGuid().ToString(), Guid.NewGuid().ToString() };
        message.Headers.Add("Idempotency-Key", keys[0]);
        var sent = await ReadAsync<MyVoiceReport>(await _anna.SendAsync(message, Ct), HttpStatusCode.Created);
        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"{Review}/{sent.Id}")
        {
            Content = JsonContent.Create(new UpdateVoiceReportRequest(Note: "Birgitte igen"), options: Json.Options),
        };
        patch.Headers.Add("Idempotency-Key", keys[1]);
        await ReadAsync<OperatorVoiceReport>(await _operator.SendAsync(patch, Ct));

        (await TextAsync(sent.Id)).ShouldContain("Birgitte igen");
        await using var db = await DbAsync();
        // Only this test's retry keys: other tests in the run say the same name to the voice endpoint itself (task 036).
        var rows = string.Concat(await db.Database.SqlQuery<string>($"""
            SELECT t::text AS "Value" FROM voice_reports t
            UNION ALL SELECT t::text FROM voice_report_consents t
            UNION ALL SELECT t::text FROM operator_actions t
            UNION ALL SELECT convert_from(response_body, 'UTF8') FROM idempotency_records WHERE response_body IS NOT NULL AND key = ANY({keys})
            """).ToListAsync(Ct));
        rows.ShouldContain("\"id\":\"" + sent.Id);
        rows.ShouldContain(sent.Id.ToString());
        rows.ShouldNotContain("Birgitte");
        rows.ShouldNotContain("Jeg mente");
    }

    /// <summary>The workspace's content is the customer's (D9): a client that sends more than the contract stores no more.</summary>
    [Fact]
    public async Task A_reading_keeps_no_titles_names_or_values_and_the_body_cannot_say_who_or_where()
    {
        var (_, other, _) = await NewWorkspaceAsync("Other");
        var reading = new VoiceReportReading(VoiceKind.Operations, null, null, ExtractorKind.Model,
            [new VoiceReportOperation(ProposalOperation.Assignee, "KUP-3", 0.7, [VoiceHold.LowConfidence])]);
        var body = JsonSerializer.SerializeToNode(Request(VoiceReportTrigger.WrongReading, reading: reading), Json.Options)!;
        var operation = body["reading"]!["operations"]![0]!;
        operation["value"] = "Jørgen Hemmelig";
        operation["issueTitle"] = "Fyringsrunde";
        body["workspaceId"] = other.Id;
        body["workspace"] = other.Slug;
        body["userId"] = Guid.NewGuid();

        var sent = await ReadAsync<MyVoiceReport>(await PostRawAsync(body), HttpStatusCode.Created);

        var stored = await TextAsync(sent.Id);
        stored.ShouldContain("KUP-3");
        stored.ShouldNotContain("Hemmelig");
        stored.ShouldNotContain("Fyringsrunde");
        sent.Workspace.ShouldBe(_workspace.Slug);
        (await GetAsync<MyVoiceReportPage>(_anna, Mine)).Items.ShouldHaveSingleItem().Id.ShouldBe(sent.Id);

        operation["issue"] = "Fyringsrunde";
        await ShouldBeProblemAsync(await PostRawAsync(body), HttpStatusCode.BadRequest, "validation");
    }

    [Fact]
    public async Task A_value_that_is_no_known_enum_member_is_refused()
    {
        var body = JsonSerializer.SerializeToNode(Request(), Json.Options)!;
        body["trigger"] = 12345;
        await ShouldBeProblemAsync(await PostRawAsync(body), HttpStatusCode.BadRequest, "validation");

        var reading = new VoiceReportReading(VoiceKind.Operations, null, null, ExtractorKind.Model,
            [new VoiceReportOperation(ProposalOperation.Assignee, "KUP-3", 0.7, [VoiceHold.LowConfidence])]);
        body = JsonSerializer.SerializeToNode(Request(VoiceReportTrigger.WrongReading, reading: reading), Json.Options)!;
        body["reading"]!["operations"]![0]!["held"]![0] = 99;
        await ShouldBeProblemAsync(await PostRawAsync(body), HttpStatusCode.BadRequest, "validation");
    }

    [Fact]
    public async Task A_typed_command_is_sent_without_audio_and_an_empty_report_is_refused()
    {
        var typed = await SendAsync(Request());
        typed.AudioSeconds.ShouldBeNull();
        await ShouldBeProblemAsync(await _anna.GetAsync($"{Mine}/{typed.Id}/audio", Ct), HttpStatusCode.NotFound, "voice_report_no_audio");

        // Nothing heard: the recording alone is the report.
        await SendAsync(Request(VoiceReportTrigger.NothingHeard, transcript: null, audio: Utterance(1)));
        await ShouldBeProblemAsync(await PostAsync(Request(transcript: " ")), HttpStatusCode.BadRequest, "voice_report_empty");
    }

    [Fact]
    public async Task Only_the_browsers_recording_format_of_one_utterance_is_stored()
    {
        await SendAsync(Request(audio: Utterance(25)));
        foreach (var bad in new[] { "<script>alert(1)</script>"u8.ToArray(), Utterance(1, rate: 44_100), Utterance(1, channels: 2), Utterance(0) })
        {
            await ShouldBeProblemAsync(await PostAsync(Request(audio: bad)), HttpStatusCode.BadRequest, "invalid_audio");
        }

        await ShouldBeProblemAsync(await PostAsync(Request(audio: Utterance(26.5))), HttpStatusCode.BadRequest, "validation");
        await ShouldBeProblemAsync(await PostAsync(Request() with { ConsentTextVersion = 99 }), HttpStatusCode.BadRequest, "validation");
    }

    [Fact]
    public async Task Ten_reports_a_day_and_deleting_one_makes_no_room()
    {
        for (var i = 0; i < 9; i++)
        {
            await SendAsync(Request());
        }

        // Two at once for the last place: one gets it.
        var both = await Task.WhenAll(PostAsync(Request()), PostAsync(Request()));
        both.Select(r => r.StatusCode).Order().ShouldBe([HttpStatusCode.Created, HttpStatusCode.TooManyRequests]);

        await ShouldBeProblemAsync(await PostAsync(Request()), HttpStatusCode.TooManyRequests, "voice_report_limit");
        var page = await GetAsync<MyVoiceReportPage>(_anna, $"{Mine}?limit=9");
        page.Items.Count.ShouldBe(9);
        (await GetAsync<MyVoiceReportPage>(_anna, $"{Mine}?limit=9&cursor={page.NextCursor}")).Items.ShouldHaveSingleItem();
        await _anna.DeleteAsync($"{Mine}/{page.Items[0].Id}", Ct);
        await ShouldBeProblemAsync(await PostAsync(Request()), HttpStatusCode.TooManyRequests, "voice_report_limit");

        _clock.Now += TimeSpan.FromHours(25);
        await SendAsync(Request());
    }

    // ---------------------------------------------------------------- switches

    [Fact]
    public async Task An_owner_turns_the_offer_off_and_sent_reports_stay_the_persons()
    {
        (await GetAsync<WorkspaceResponse>(_anna, Ws)).VoiceReports.ShouldBe(VoiceReportSetting.Allowed);
        var sent = await SendAsync(Request());
        var bob = await JoinAsync();
        var off = new UpdateWorkspaceRequest(VoiceReports: VoiceReportSetting.Off);
        await ShouldBeProblemAsync(await bob.PatchAsJsonAsync(Ws, off, Json.Options, Ct), HttpStatusCode.Forbidden, "insufficient_role");

        (await ReadAsync<WorkspaceResponse>(await _anna.PatchAsJsonAsync(Ws, off, Json.Options, Ct))).VoiceReports.ShouldBe(VoiceReportSetting.Off);

        await ShouldBeProblemAsync(await PostAsync(Request()), HttpStatusCode.Forbidden, "voice_reports_off");
        await ShouldBeProblemAsync(await PostAsync(Request(), bob), HttpStatusCode.Forbidden, "voice_reports_off");
        (await _anna.DeleteAsync($"{Mine}/{sent.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_server_that_turned_reports_off_offers_and_takes_none()
    {
        await using var selfHosted = _app.WithWebHostBuilder(b => b.UseSetting("VoiceReports:Enabled", "false"));
        var anna = Client(KuproApiFactory.CreateJwt(_annaUser), selfHosted);

        (await GetAsync<WorkspaceResponse>(anna, Ws)).VoiceReports.ShouldBeNull();
        await ShouldBeProblemAsync(await PostAsync(Request(), anna), HttpStatusCode.Forbidden, "voice_reports_off");
    }

    // ---------------------------------------------------------------- who can reach one

    [Fact]
    public async Task Nobody_but_the_person_and_operators_reaches_a_report()
    {
        var bob = await JoinAsync();
        var sent = await ReadAsync<MyVoiceReport>(await PostAsync(Request(audio: Utterance(1)), bob), HttpStatusCode.Created);

        // Anna owns the workspace it was said in.
        (await GetAsync<MyVoiceReportPage>(_anna, Mine)).Items.ShouldBeEmpty();
        await ShouldBeProblemAsync(await _anna.GetAsync($"{Mine}/{sent.Id}", Ct), HttpStatusCode.NotFound, "voice_report_not_found");
        await ShouldBeProblemAsync(await _anna.GetAsync($"{Mine}/{sent.Id}/audio", Ct), HttpStatusCode.NotFound, "voice_report_not_found");
        await ShouldBeProblemAsync(await _anna.DeleteAsync($"{Mine}/{sent.Id}", Ct), HttpStatusCode.NotFound, "voice_report_not_found");
        foreach (var path in new[] { "", "/summary", $"/{sent.Id}", $"/{sent.Id}/audio" })
        {
            (await _anna.GetAsync(Review + path, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, path);
        }

        (await _anna.PatchAsJsonAsync($"{Review}/{sent.Id}", new UpdateVoiceReportRequest(VoiceReportStatus.Closed), Json.Options, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await _anna.DeleteAsync($"{Review}/{sent.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Bob's own agent, and his token for one workspace, can't read what he said; his agent can't consent for him.
        var agent = Client((await NewTokenAsync(bob, new CreateApiTokenRequest("a", ApiTokenKind.Agent, "helper", Workspace: _workspace.Slug))).Secret);
        var limited = Client((await NewTokenAsync(bob, new CreateApiTokenRequest("l", ApiTokenKind.Personal, Workspace: _workspace.Slug))).Secret);
        (await agent.GetAsync($"{Mine}/{sent.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await limited.GetAsync(Mine, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await ShouldBeProblemAsync(await PostAsync(Request(), agent), HttpStatusCode.Forbidden, "people_only");
        (await ObjectsAsync(sent.Id)).Count.ShouldBe(2, "nobody else deleted it");
    }

    // ---------------------------------------------------------------- operators

    [Fact]
    public async Task An_operator_reviews_a_report_and_every_look_is_logged()
    {
        var wav = Utterance(2);
        var sent = await SendAsync(Request(audio: wav));

        var list = await _operator.GetStringAsync($"{Review}?status=new&language=da&trigger=notUnderstood&limit=200", Ct);
        list.ShouldContain(sent.Id.ToString());
        list.ShouldNotContain(_workspace.Slug);
        list.ShouldNotContain("Birgitte");
        (await GetAsync<OperatorVoiceReportPage>(_operator, $"{Review}?language=en&limit=200")).Items.ShouldNotContain(r => r.Id == sent.Id);
        (await LogAsync(sent.Id)).ShouldBeEmpty("the list shows metadata only");
        await using (var db = await DbAsync())
        {
            var olga = await db.Users.Where(u => u.ExternalId == _olga.Subject).Select(u => u.Id).SingleAsync(Ct);
            (await db.OperatorActions.Where(a => a.OperatorId == olga && a.Kind == OperatorActionKind.ListVoiceReports).OrderBy(a => a.Id).Select(a => a.Note).ToListAsync(Ct))
                .ShouldBe(["trigger=notunderstood language=da status=new from=0", "trigger=any language=en status=any from=0"], "listing is logged too (D5)");
        }

        var opened = await GetAsync<OperatorVoiceReportDetail>(_operator, $"{Review}/{sent.Id}");
        opened.Content!.Transcript.ShouldBe(Secret);
        opened.Report.DaysLeft.ShouldBe(29);
        (await _operator.GetByteArrayAsync($"{Review}/{sent.Id}/audio", Ct)).ShouldBe(wav);

        await ReadAsync<OperatorVoiceReport>(await PatchAsync(sent.Id, new UpdateVoiceReportRequest(VoiceReportStatus.Fixing, Note: "støj")));
        (await GetAsync<OperatorVoiceReportDetail>(_operator, $"{Review}/{sent.Id}")).OperatorNote.ShouldBe("støj");
        await ShouldBeProblemAsync(await _operator.PatchAsync($"{Review}/{sent.Id}",
            new StringContent("""{"status":9}""", System.Text.Encoding.UTF8, "application/json"), Ct), HttpStatusCode.BadRequest, "validation");
        (await GetAsync<MyVoiceReportDetail>(_anna, $"{Mine}/{sent.Id}")).Report.Status.ShouldBe(VoiceReportStatus.Fixing);
        (await _anna.GetStringAsync($"{Mine}/{sent.Id}", Ct)).ShouldNotContain("operatorNote");
        (await ObjectsAsync(sent.Id)).Count.ShouldBe(2, "fixing keeps the recording, to listen again");

        (await LogAsync(sent.Id)).ShouldBe([OperatorActionKind.OpenVoiceReport, OperatorActionKind.ListenVoiceReport,
            OperatorActionKind.UpdateVoiceReport, OperatorActionKind.OpenVoiceReport]);
    }

    [Fact]
    public async Task Closing_deletes_the_recording_and_the_text_at_once_and_for_good()
    {
        var sent = await SendAsync(Request(audio: Utterance(1)));

        var closed = await ReadAsync<OperatorVoiceReport>(await PatchAsync(sent.Id, new UpdateVoiceReportRequest(VoiceReportStatus.Closed, CorpusCase: true)));

        closed.Status.ShouldBe(VoiceReportStatus.Closed);
        closed.CorpusCase.ShouldBeTrue();
        (await ObjectsAsync(sent.Id)).ShouldBeEmpty();
        (await ConsentAsync(sent.Id))!.DeletedBy.ShouldBe(VoiceReportDeletion.Operator);
        (await GetAsync<OperatorVoiceReportDetail>(_operator, $"{Review}/{sent.Id}")).Content.ShouldBeNull();
        var mine = await GetAsync<MyVoiceReportDetail>(_anna, $"{Mine}/{sent.Id}");
        mine.Report.Status.ShouldBe(VoiceReportStatus.Closed);
        mine.Content.ShouldBeNull();
        await ShouldBeProblemAsync(await PatchAsync(sent.Id, new UpdateVoiceReportRequest(VoiceReportStatus.New)), HttpStatusCode.Conflict, "voice_report_closed");
        await ShouldBeProblemAsync(await PatchAsync(sent.Id, new UpdateVoiceReportRequest(Note: "x")), HttpStatusCode.Conflict, "voice_report_closed");

        // A copy that survived, such as from a bucket restored behind the database, still can't be played.
        await Storage.PutBytesAsync($"voice-reports/{_workspace.Id}/{sent.Id}.wav", Utterance(1), "audio/wav", Ct);
        await ShouldBeProblemAsync(await _anna.GetAsync($"{Mine}/{sent.Id}/audio", Ct), HttpStatusCode.NotFound, "voice_report_no_audio");
        await ShouldBeProblemAsync(await _operator.GetAsync($"{Review}/{sent.Id}/audio", Ct), HttpStatusCode.NotFound, "voice_report_no_audio");
        await Storage.DeleteAsync($"voice-reports/{_workspace.Id}/{sent.Id}.wav", Ct);

        // The sweep doesn't take a closed report for one that lost its objects.
        _clock.Now += TimeSpan.FromHours(2);
        await PurgeAsync();
        (await RowExistsAsync(sent.Id)).ShouldBeTrue();
    }

    [Fact]
    public async Task An_operator_deletes_a_report_with_someone_elses_voice_and_cannot_write_on_a_deleted_one()
    {
        var unusable = await SendAsync(Request(audio: Utterance(1)));
        (await _operator.DeleteAsync($"{Review}/{unusable.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ObjectsAsync(unusable.Id)).ShouldBeEmpty();
        (await LogAsync(unusable.Id)).ShouldBe([OperatorActionKind.DeleteVoiceReport]);

        var withdrawn = await SendAsync(Request());
        await _anna.DeleteAsync($"{Mine}/{withdrawn.Id}", Ct);
        await ShouldBeProblemAsync(await PatchAsync(withdrawn.Id, new UpdateVoiceReportRequest(Note: "x")), HttpStatusCode.NotFound, "voice_report_not_found");
        (await ObjectsAsync(withdrawn.Id)).ShouldBeEmpty("a note must not bring the text back");

        var lost = await SendAsync(Request());
        await Storage.DeleteAsync($"voice-reports/{_workspace.Id}/{lost.Id}.json", Ct);
        await ShouldBeProblemAsync(await PatchAsync(lost.Id, new UpdateVoiceReportRequest(Note: "x")), HttpStatusCode.NotFound, "voice_report_no_text");
        (await LogAsync(lost.Id)).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_operators_agent_gets_the_counts_and_nothing_people_said()
    {
        var sent = await SendAsync(Request());
        await GetAsync<OperatorVoiceReportDetail>(_operator, $"{Review}/{sent.Id}");
        await using var mcp = await McpAsync(_operatorToken);

        var result = await mcp.CallToolAsync("operator", new Dictionary<string, object?> { ["action"] = "voiceReports" }, cancellationToken: Ct);

        var text = string.Concat(result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(c => c.Text));
        JsonNode.Parse(text)!["new"]!.GetValue<int>().ShouldBeGreaterThan(0);
        text.ShouldNotContain("Birgitte");

        // Nor which report was opened: the log an agent reads leaves voice reports out.
        var log = await mcp.CallToolAsync("operator", new Dictionary<string, object?> { ["action"] = "log", ["limit"] = 200 }, cancellationToken: Ct);
        string.Concat(log.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(c => c.Text)).ShouldNotContain(sent.Id.ToString());
        (await _operator.GetStringAsync("/api/v1/operator/actions?limit=200", Ct)).ShouldContain(sent.Id.ToString(), Case.Insensitive,
            "the backoffice log keeps them");
    }

    // ---------------------------------------------------------------- retention

    [Fact]
    public async Task Everything_is_gone_a_day_before_the_30_and_the_consent_a_year_later()
    {
        var sent = await SendAsync(Request(audio: Utterance(1)));
        var closed = await SendAsync(Request());
        await PatchAsync(closed.Id, new UpdateVoiceReportRequest(VoiceReportStatus.Closed));

        _clock.Now = sent.SentAt.AddDays(29).AddMinutes(-1);
        await PurgeAsync();
        (await ObjectsAsync(sent.Id)).Count.ShouldBe(2);

        _clock.Now = sent.SentAt.AddDays(29).AddMinutes(1);
        await PurgeAsync();
        (await ObjectsAsync(sent.Id)).ShouldBeEmpty();
        (await RowExistsAsync(sent.Id)).ShouldBeFalse();
        (await RowExistsAsync(closed.Id)).ShouldBeFalse();
        (await ConsentAsync(sent.Id))!.DeletedBy.ShouldBe(VoiceReportDeletion.Expired);
        (await ConsentAsync(closed.Id))!.DeletedBy.ShouldBe(VoiceReportDeletion.Operator);

        _clock.Now = _clock.Now.AddMonths(12).AddMinutes(1);
        await PurgeAsync();
        (await ConsentAsync(sent.Id)).ShouldBeNull();
    }

    [Fact]
    public async Task Retention_runs_with_the_feature_turned_off()
    {
        var sent = await SendAsync(Request());
        _clock.Now = sent.SentAt.AddDays(29).AddMinutes(1);
        await using var off = _app.WithWebHostBuilder(b => b.UseSetting("VoiceReports:Enabled", "false"));

        await PurgeAsync(off);

        (await ObjectsAsync(sent.Id)).ShouldBeEmpty();
    }

    /// <summary>Nothing is marked deleted that isn't: a database restore would bring back a report whose objects stayed.</summary>
    [Fact]
    public async Task With_object_storage_off_nothing_is_marked_deleted_and_retention_fails_until_it_is_back()
    {
        var sent = await SendAsync(Request(audio: Utterance(1)));
        _clock.Now = sent.SentAt.AddDays(29).AddMinutes(1);
        await using (var noStorage = _app.WithWebHostBuilder(b => b.UseSetting("Storage:ServiceUrl", "")))
        {
            var anna = Client(KuproApiFactory.CreateJwt(_annaUser), noStorage);
            var olga = Client(_operatorToken, noStorage);
            await ShouldBeProblemAsync(await anna.DeleteAsync($"{Mine}/{sent.Id}", Ct), HttpStatusCode.ServiceUnavailable, "voice_reports_unavailable");
            await ShouldBeProblemAsync(await olga.PatchAsJsonAsync($"{Review}/{sent.Id}", new UpdateVoiceReportRequest(VoiceReportStatus.Closed), Json.Options, Ct),
                HttpStatusCode.ServiceUnavailable, "voice_reports_unavailable");
            await ShouldBeProblemAsync(await olga.DeleteAsync($"{Review}/{sent.Id}", Ct), HttpStatusCode.ServiceUnavailable, "voice_reports_unavailable");
            await Should.ThrowAsync<InvalidOperationException>(() => PurgeAsync(noStorage), "a run that left the objects isn't a success");
        }

        (await RowExistsAsync(sent.Id)).ShouldBeTrue();
        (await ConsentAsync(sent.Id))!.DeletedAt.ShouldBeNull();
        (await ObjectsAsync(sent.Id)).Count.ShouldBe(2);

        await PurgeAsync();
        (await RowExistsAsync(sent.Id)).ShouldBeFalse();
        (await ObjectsAsync(sent.Id)).ShouldBeEmpty();
        (await ConsentAsync(sent.Id))!.DeletedBy.ShouldBe(VoiceReportDeletion.Expired);
    }

    /// <summary>A send that failed after its upload, and a database restored to before the person deleted a report.</summary>
    [Fact]
    public async Task Leftovers_on_either_side_are_swept_but_a_report_being_sent_is_not()
    {
        var orphan = $"voice-reports/{_workspace.Id}/{Guid.CreateVersion7()}.wav";
        await Storage.PutBytesAsync(orphan, Utterance(1), "audio/wav", Ct);
        var restored = await SendAsync(Request());
        await Storage.DeleteAsync($"voice-reports/{_workspace.Id}/{restored.Id}.json", Ct);

        await PurgeAsync();
        (await Storage.SizeAsync(orphan, Ct)).ShouldNotBeNull("it may be a report whose row is about to be saved");
        (await RowExistsAsync(restored.Id)).ShouldBeTrue();

        _clock.Now += TimeSpan.FromHours(2);
        var kept = await SendAsync(Request());
        await PurgeAsync();
        (await Storage.SizeAsync(orphan, Ct)).ShouldBeNull();
        (await RowExistsAsync(restored.Id)).ShouldBeFalse();
        (await RowExistsAsync(kept.Id)).ShouldBeTrue();
        (await ObjectsAsync(kept.Id)).ShouldHaveSingleItem();
    }

    /// <summary>An erasure that deleted the recording and then failed: the sweep finishes it, the text included.</summary>
    [Fact]
    public async Task A_half_erased_report_is_finished_by_the_sweep()
    {
        var half = await SendAsync(Request(audio: Utterance(1)));
        await Storage.DeleteAsync($"voice-reports/{_workspace.Id}/{half.Id}.wav", Ct);

        _clock.Now += TimeSpan.FromHours(2);
        await PurgeAsync();
        (await RowExistsAsync(half.Id)).ShouldBeFalse();
        (await ObjectsAsync(half.Id)).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_inbox_is_told_once_that_reports_are_about_to_go_and_nothing_about_them()
    {
        var sent = await SendAsync(Request());

        _clock.Now = sent.SentAt.AddDays(22).AddMinutes(-1);
        await RemindAsync();
        _email.To(OperatorEmail).ShouldBeEmpty();

        // Without an address nothing is marked, so the email goes once one is set.
        _clock.Now = sent.SentAt.AddDays(22).AddMinutes(1);
        await using (var noAddress = _app.WithWebHostBuilder(b => b.UseSetting("Beta:OperatorEmail", "")))
        {
            await RemindAsync(noAddress);
        }

        _email.To(OperatorEmail).ShouldBeEmpty();
        await RemindAsync();
        await RemindAsync();
        var mail = _email.To(OperatorEmail).ShouldHaveSingleItem();
        mail.Subject.ShouldContain("to review");
        mail.Body.ShouldContain("/operator?view=voiceReports");
        (mail.Subject + mail.Body).ShouldNotContain("Birgitte");
        mail.Body.ShouldNotContain(_workspace.Slug);
        mail.Body.ShouldNotContain(_annaUser.Email);
    }

    // ---------------------------------------------------------------- CLI

    [Fact]
    public async Task The_cli_sends_a_miss_only_after_a_yes_that_no_flag_can_give()
    {
        var token = (await NewTokenAsync(_anna, new CreateApiTokenRequest("cli", ApiTokenKind.Personal))).Secret;
        string[] say = ["say", "bla bla Birgitte", "--report", "--yes", "--language", "da"];

        var scripted = await CliAsync(token, null, say);
        scripted.Exit.ShouldBe(1);
        scripted.Error.ShouldContain("needs a terminal");
        (await CliAsync(token, "n\n", say)).Out.ShouldContain("Nothing was sent.");
        (await CliAsync(token, "\n", say)).Out.ShouldContain("Nothing was sent.");
        (await GetAsync<MyVoiceReportPage>(_anna, Mine)).Items.ShouldBeEmpty();

        var sent = await CliAsync(token, "y\nflyt KUP-3\n", say);
        sent.Exit.ShouldBe(0, sent.Error);
        sent.Out.ShouldContain("never to train AI models");
        var report = (await GetAsync<MyVoiceReportPage>(_anna, Mine)).Items.ShouldHaveSingleItem();
        var detail = await GetAsync<MyVoiceReportDetail>(_anna, $"{Mine}/{report.Id}");
        detail.Content!.Transcript.ShouldBe("bla bla Birgitte");
        detail.Content.Note.ShouldBe("flyt KUP-3");
        detail.Content.Reading!.Kind.ShouldBe(VoiceKind.None);
        detail.Report.Language.ShouldBe("da");

        (await CliAsync(token, null, "me", "voice-reports", "list")).Out.ShouldContain(report.Id.ToString());
        (await CliAsync(token, null, "me", "voice-reports", "show", report.Id.ToString())).Out.ShouldContain("bla bla Birgitte");
        (await CliAsync(token, null, "me", "voice-reports", "delete", report.Id.ToString())).Exit.ShouldBe(0);
        (await ObjectsAsync(report.Id)).ShouldBeEmpty();

        (await CliAsync(token, null, "workspace", "update", "--voice-reports", "off")).Exit.ShouldBe(0);
        (await CliAsync(token, "y\n\n", say)).Out.ShouldContain("Voice reports are off here");
    }

    [Fact]
    public async Task An_operator_reviews_from_the_cli()
    {
        var wav = Utterance(1);
        var sent = await SendAsync(Request(audio: wav));
        var id = sent.Id.ToString();
        var file = Path.Combine(Path.GetTempPath(), $"{id}.wav");
        try
        {
            (await CliAsync(_operatorToken, null, "operator", "voice-reports", "list", "--status", "new", "--limit", "200")).Out.ShouldContain(id);
            (await CliAsync(_operatorToken, null, "operator", "voice-reports", "summary")).Out.ShouldContain("Oldest new");
            (await CliAsync(_operatorToken, null, "operator", "voice-reports", "show", id)).Out.ShouldContain(Secret);
            (await CliAsync(_operatorToken, null, "operator", "voice-reports", "audio", id, "--output", file)).Exit.ShouldBe(0);
            (await File.ReadAllBytesAsync(file, Ct)).ShouldBe(wav);
            (await CliAsync(_operatorToken, null, "operator", "voice-reports", "update", id, "--status", "closed", "--corpus-case", "true")).Out
                .ShouldContain("deleted");
            (await CliAsync(_operatorToken, null, "operator", "voice-reports", "delete", id)).Exit.ShouldBe(0);
            (await RowExistsAsync(sent.Id)).ShouldBeFalse();
        }
        finally
        {
            File.Delete(file);
        }
    }

    // ---------------------------------------------------------------- helpers

    private static CreateVoiceReportRequest Request(VoiceReportTrigger trigger = VoiceReportTrigger.NotUnderstood, string? transcript = Secret,
        byte[]? audio = null, VoiceReportReading? reading = null) =>
        new(trigger, 1, "da", "da", transcript, audio,
            reading ?? new VoiceReportReading(VoiceKind.None, VoiceReason.NotUnderstood, null, ExtractorKind.Keyword, null),
            "Jeg mente KUP-3", "/$workspace/issues/$key", "topBar", "Firefox 140", "Windows", "1.2.3", 420);

    /// <summary>What web/src/lib/microphone.ts records: a 44-byte header and 16-bit samples.</summary>
    private static byte[] Utterance(double seconds, int rate = 16_000, short channels = 1)
    {
        var samples = new byte[(int)(seconds * rate) * 2 * channels];
        new Random(1).NextBytes(samples);
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write("RIFF"u8);
        w.Write(36 + samples.Length);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write(channels);
        w.Write(rate);
        w.Write(rate * 2 * channels);
        w.Write((short)(2 * channels));
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(samples.Length);
        w.Write(samples);
        return stream.ToArray();
    }

    private Task<HttpResponseMessage> PostAsync(CreateVoiceReportRequest request, HttpClient? client = null) =>
        (client ?? _anna).PostAsJsonAsync($"{Ws}/voice/reports", request, Json.Options, Ct);

    private Task<HttpResponseMessage> PostRawAsync(JsonNode body) =>
        _anna.PostAsync($"{Ws}/voice/reports", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), Ct);

    private async Task<MyVoiceReport> SendAsync(CreateVoiceReportRequest request) => await ReadAsync<MyVoiceReport>(await PostAsync(request), HttpStatusCode.Created);

    private Task<HttpResponseMessage> PatchAsync(Guid id, UpdateVoiceReportRequest request) =>
        _operator.PatchAsJsonAsync($"{Review}/{id}", request, Json.Options, Ct);

    /// <summary>A Member of Anna's workspace.</summary>
    private async Task<HttpClient> JoinAsync()
    {
        var user = TestUser.New("Bob Member");
        var member = await ReadAsync<MemberResponse>(await _anna.PostAsJsonAsync($"{Ws}/members",
            new InviteMemberRequest(user.Email, WorkspaceRole.Member), Json.Options, Ct), HttpStatusCode.Created);
        var client = Client(KuproApiFactory.CreateJwt(user));
        (await client.PostAsync($"/api/v1/invites/{member.Id}/accept", null, Ct)).EnsureSuccessStatusCode();
        return client;
    }

    private HttpClient Client(string bearer, WebApplicationFactory<Program>? app = null)
    {
        var client = (app ?? _app).CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return client;
    }

    private ObjectStorage Storage => _app.Services.GetRequiredService<ObjectStorage>();

    private async Task<List<string>> ObjectsAsync(Guid report) =>
        [.. (await Storage.ListAsync("voice-reports/", Ct)).Select(o => o.Key).Where(k => k.Contains(report.ToString(), StringComparison.Ordinal))];

    private async Task<string> TextAsync(Guid report)
    {
        await using var stream = await Storage.OpenReadAsync($"voice-reports/{_workspace.Id}/{report}.json", Ct);
        return JsonSerializer.Serialize(await JsonNode.ParseAsync(stream!, cancellationToken: Ct), Readable);
    }

    private async Task PurgeAsync(WebApplicationFactory<Program>? app = null)
    {
        await using var scope = (app ?? _app).Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<VoiceReportService>().PurgeAsync(Ct);
    }

    private async Task RemindAsync(WebApplicationFactory<Program>? app = null)
    {
        await using var scope = (app ?? _app).Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<VoiceReportService>().RemindAsync(Ct);
    }

    private async Task<KuproDbContext> DbAsync() =>
        await _app.Services.CreateScope().ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>().CreateDbContextAsync(Ct);

    private async Task<VoiceReportConsent?> ConsentAsync(Guid report)
    {
        await using var db = await DbAsync();
        return await db.VoiceReportConsents.AsNoTracking().SingleOrDefaultAsync(c => c.Id == report, Ct);
    }

    private async Task<bool> RowExistsAsync(Guid report)
    {
        await using var db = await DbAsync();
        return await db.VoiceReports.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AnyAsync(r => r.Id == report, Ct);
    }

    private async Task<List<OperatorActionKind>> LogAsync(Guid report)
    {
        await using var db = await DbAsync();
        return await db.OperatorActions.Where(a => a.Note!.StartsWith(report.ToString())).OrderBy(a => a.Id).Select(a => a.Kind).ToListAsync(Ct);
    }

    private async Task<(int Exit, string Out, string Error)> CliAsync(string bearer, string? stdin, params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var config = new CliConfig { InMemory = true, Url = "http://localhost", Token = bearer, Workspace = _workspace.Slug };
        CliApp.Runtime.Value = new CliRuntime(config, stdout, stderr, _app.Server.CreateHandler(), false, stdin is null ? null : new StringReader(stdin));
        var exit = await CliApp.BuildRoot().Parse(args)
            .InvokeAsync(new System.CommandLine.InvocationConfiguration { Error = stderr, Output = stdout }, Ct);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private async Task<ModelContextProtocol.Client.McpClient> McpAsync(string token)
    {
        var http = Client(token);
        var transport = new ModelContextProtocol.Client.HttpClientTransport(new ModelContextProtocol.Client.HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"),
            TransportMode = ModelContextProtocol.Client.HttpTransportMode.StreamableHttp,
        }, http, ownsHttpClient: true);
        return await ModelContextProtocol.Client.McpClient.CreateAsync(transport, cancellationToken: Ct);
    }

    private sealed class TestClock : TimeProvider
    {
        // Whole milliseconds: Postgres keeps microseconds, so a finer time doesn't survive the round trip.
        public DateTimeOffset Now { get; set; } = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class RecordingEmail : IEmailSender
    {
        private readonly ConcurrentQueue<EmailMessage> _sent = new();

        public List<EmailMessage> To(string address) => [.. _sent.Where(m => m.To == address)];

        public Task SendAsync(EmailMessage message, CancellationToken ct)
        {
            _sent.Enqueue(message);
            return Task.CompletedTask;
        }
    }
}
