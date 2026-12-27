using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Kupro.Api.Data;
using Kupro.Api.Features.Ai;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Voice;
using Kupro.Api.Tenancy;
using Kupro.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kupro.Tests.Features;

/// <summary>
/// Task 083: a metered AI call against a fake vendor behind the HTTP client, so the real adapters read the answers. An
/// answer that isn't what was asked for counts as a failed vendor: nothing said is lost, and it is never a <c>500</c>.
/// </summary>
[Collection(nameof(StorageTests))]
public sealed class AiCallsTests(PostgresFixture postgres, StorageFixture storage)
    : ApiTestBase(postgres, Settings(storage)), IClassFixture<StorageFixture>
{
    private const string KuproKey = "kupro-key";
    private const string OwnKey = "own-key-000001";
    private const string Html = "<html><body>Sign in to continue</body></html>";

    /// <summary>Only the key ring from the storage fixture, as in <see cref="AiConnectionTests"/>.</summary>
    private static Dictionary<string, string?> Settings(StorageFixture storage) => new(storage.Settings.Where(s => s.Key.StartsWith("KeyStorage:", StringComparison.Ordinal)))
    {
        ["MeetingAgent:Transcription:Endpoint"] = "https://speech.test/v1",
        ["MeetingAgent:Transcription:Model"] = "speech",
        ["MeetingAgent:Transcription:ApiKey"] = KuproKey,
        ["MeetingAgent:Extraction:Endpoint"] = "https://llm.test/v1",
        ["MeetingAgent:Extraction:Model"] = "llm",
        ["MeetingAgent:Extraction:ApiKey"] = KuproKey,
        ["MeetingAgent:Budget:HoursPerSeat"] = "1",
        ["MeetingAgent:Budget:EuroPerHour"] = "1",
        ["MeetingAgent:Budget:DailyCeilingEuro"] = "1",
        ["Voice:Reader"] = "Model",
    };

    private readonly FakeVendor _vendor = new();
    private readonly TestClock _clock = new();
    private WebApplicationFactory<Program> _app = null!;

    /// <summary>One of each kind the features must survive; <see cref="Vendor_behaviour_becomes_an_outcome"/> has them all.</summary>
    public static TheoryData<string> Unreadable => ["html", "cut off", "text confidence"];

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _app = Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton<TimeProvider>(_clock);
            s.AddHttpClient(AiHttp.Server).ConfigurePrimaryHttpMessageHandler(() => _vendor);
            s.AddHttpClient(AiHttp.Workspace).ConfigurePrimaryHttpMessageHandler(() => _vendor);
        }));
    }

    public override async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await base.DisposeAsync();
    }

    [Theory]
    [InlineData("fine", AiOutcome.Answered, 1000)]
    [InlineData("one bad action", AiOutcome.Answered, 1000)]
    [InlineData("401", AiOutcome.Failed, 0)]
    [InlineData("403", AiOutcome.Failed, 0)]
    [InlineData("500", AiOutcome.Failed, 0)]
    [InlineData("timeout", AiOutcome.Failed, 0)]
    [InlineData("hangs", AiOutcome.TimedOut, 0)]
    [InlineData("html", AiOutcome.Failed, 0)]
    [InlineData("empty", AiOutcome.Failed, 0)]
    [InlineData("list", AiOutcome.Failed, 0)]
    [InlineData("error", AiOutcome.Failed, 0)]
    [InlineData("text choices", AiOutcome.Failed, 0)]
    [InlineData("no content", AiOutcome.Failed, 1000)]
    [InlineData("chatty", AiOutcome.Failed, 1000)]
    [InlineData("cut off", AiOutcome.Failed, 1000)]
    [InlineData("no actions", AiOutcome.Failed, 1000)]
    [InlineData("text actions", AiOutcome.Failed, 1000)]
    [InlineData("text confidence", AiOutcome.Failed, 1000)]
    [InlineData("number issue", AiOutcome.Failed, 1000)]
    [InlineData("unknown operation", AiOutcome.Failed, 1000)]
    [InlineData("401", AiOutcome.KeyRejected, 0, true)]
    [InlineData("403", AiOutcome.KeyRejected, 0, true)]
    [InlineData("fine", AiOutcome.Answered, 1000, true)]
    [InlineData("500", AiOutcome.Failed, 0, true)]
    [InlineData("html", AiOutcome.Failed, 0, true)]
    public async Task Vendor_behaviour_becomes_an_outcome(string behaviour, AiOutcome outcome, long tokens, bool ownKey = false)
    {
        var (client, ws) = await WorkspaceAsync();
        if (ownKey)
        {
            await ConnectAsync(client, ws);
        }

        _vendor.Answer = Behaves(behaviour);
        var answer = await ExtractAsync(ws, behaviour == "hangs" ? TimeSpan.FromMilliseconds(100) : null);

        answer.Outcome.ShouldBe(outcome);
        (answer.Value?.Actions.ShouldHaveSingleItem().IssueReference).ShouldBe(outcome == AiOutcome.Answered ? "KUP-1" : null);
        _vendor.Keys.ShouldBe([ownKey ? OwnKey : KuproKey], "one call, never repeated with the other key");
        var used = (await UsageAsync(ws)).Where(u => u.InputTokens > 0).ToList();
        used.Sum(u => u.InputTokens).ShouldBe(tokens);
        used.ShouldAllBe(u => u.Feature == AiFeature.Voice && u.PaidBy == (ownKey ? AiPaidBy.Workspace : AiPaidBy.Kupro), "booked on the feature that asked");
        if (ownKey)
        {
            (await GetAsync<AiStatusResponse>(client, $"{ws}/ai")).Connections.ShouldHaveSingleItem().Status
                .ShouldBe(outcome == AiOutcome.KeyRejected ? AiConnectionStatus.Rejected : AiConnectionStatus.Healthy);
            _vendor.Keys.Clear();
            (await ExtractAsync(ws)).Outcome.ShouldBe(outcome);
            _vendor.Keys.ShouldBe(outcome == AiOutcome.KeyRejected ? [] : [OwnKey], "a rejected key isn't tried again, and Kupro's isn't borrowed");
        }
    }

    [Theory]
    [InlineData(1, true, false, AiOutcome.HoursSpent)]
    [InlineData(2, false, true, AiOutcome.DailyCeiling)]
    // Tomorrow doesn't help a workspace without hours, so it isn't told so.
    [InlineData(3, true, true, AiOutcome.HoursSpent)]
    public async Task Over_budget_nothing_is_called_and_an_own_key_still_works(int day, bool hoursSpent, bool ceiling, AiOutcome outcome)
    {
        // The daily spend is server-wide and the database shared: a day of its own per case.
        _clock.Now = new DateTimeOffset(2033, 2, day, 12, 0, 0, TimeSpan.Zero);
        var (client, ws) = await WorkspaceAsync();
        await InDbAsync(async db =>
        {
            var id = await WorkspaceIdAsync(db, ws);
            if (hoursSpent)
            {
                db.Add(new MeetingUsage { WorkspaceId = id, Period = new DateOnly(2033, 2, 1), PaidBy = AiPaidBy.Kupro, Feature = AiFeature.Meetings, CostCents = 100 });
            }

            if (ceiling)
            {
                db.Add(new MeetingAgentSpend { Day = new DateOnly(2033, 2, day), CostCents = 100 });
            }

            await db.SaveChangesAsync(Ct);
            return 0;
        });
        _vendor.Answer = Behaves("fine");

        (await ExtractAsync(ws)).Outcome.ShouldBe(outcome);
        _vendor.Keys.ShouldBeEmpty();
        var usage = (await GetAsync<MeetingSettingsResponse>(client, $"{ws}/meeting-settings")).Usage!;
        (usage.Spent, usage.DailyLimit).ShouldBe((true, outcome == AiOutcome.DailyCeiling));
        var typed = await ReadAsync<VoiceInterpretation>(await client.PostAsJsonAsync($"{ws}/voice/interpret",
            new VoiceInterpretRequest("KUP-1 is done"), Json.Options, Ct));
        (typed.BudgetSpent, typed.DailyLimit).ShouldBe((true, outcome == AiOutcome.DailyCeiling));
        await ShouldBeProblemAsync(await PostWavAsync(client, $"{ws}/voice/transcribe"), HttpStatusCode.Conflict,
            outcome == AiOutcome.DailyCeiling ? "ai_daily_limit" : "ai_budget_spent");

        await ConnectAsync(client, ws);
        (await ExtractAsync(ws)).Outcome.ShouldBe(AiOutcome.Answered);
        _vendor.Keys.ShouldBe([OwnKey]);
    }

    [Fact]
    public async Task Without_a_model_there_is_no_call()
    {
        var (_, ws) = await WorkspaceAsync();
        await using var app = _app.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.PostConfigure<MeetingAgentOptions>(o => o.Extraction = new ModelRoute())));

        (await ExtractAsync(ws, app: app)).Outcome.ShouldBe(AiOutcome.NoModel);
    }

    [Fact]
    public async Task The_person_leaving_is_not_the_vendor_failing()
    {
        var (_, ws) = await WorkspaceAsync();
        using var gone = new CancellationTokenSource();
        _vendor.Answer = async (_, ct) =>
        {
            await gone.CancelAsync();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("Not reached.");
        };

        await Should.ThrowAsync<OperationCanceledException>(() => ExtractAsync(ws, ct: gone.Token));
    }

    [Theory]
    [MemberData(nameof(Unreadable))]
    public async Task A_meeting_sentence_is_saved_with_keyword_proposals_when_the_answer_is_malformed(string behaviour)
    {
        var (client, ws) = await WorkspaceAsync();
        var meeting = await ReadAsync<MeetingResponse>(await client.PostAsJsonAsync($"{ws}/meetings",
            new StartMeetingRequest("KUP"), Json.Options, Ct), HttpStatusCode.Created);
        _vendor.Answer = Behaves(behaviour);

        var heard = await ReadAsync<TranscriptResult>(await client.PostAsJsonAsync($"{ws}/meetings/{meeting.Id}/transcript",
            new TranscriptRequest("KUP-1 is done."), Json.Options, Ct));

        heard.Extractor.ShouldBe(ExtractorKind.Keyword);
        heard.Proposals.ShouldHaveSingleItem().Operation.ShouldBe(ProposalOperation.State);
        (await GetAsync<List<TranscriptSegmentResponse>>(client, $"{ws}/meetings/{meeting.Id}/transcript")).ShouldHaveSingleItem();
    }

    [Theory]
    [MemberData(nameof(Unreadable))]
    public async Task A_voice_command_gets_the_offline_reading_when_the_answer_is_malformed(string behaviour)
    {
        var (client, ws) = await WorkspaceAsync();
        _vendor.Answer = Behaves(behaviour);

        var reading = await ReadAsync<VoiceInterpretation>(await client.PostAsJsonAsync($"{ws}/voice/interpret",
            new VoiceInterpretRequest("KUP-1 is done"), Json.Options, Ct));

        reading.Extractor.ShouldBe(ExtractorKind.Keyword);
        reading.Operations.ShouldHaveSingleItem().Operation.ShouldBe(ProposalOperation.State);
    }

    [Theory]
    [InlineData(Html, 0)]
    [InlineData("""{"text":7}""", 30)]
    [InlineData("""{"error":"overloaded"}""", 30)]
    public async Task Speech_to_text_that_answers_with_something_else_is_unavailable_not_a_500(string body, double seconds)
    {
        var (client, ws) = await WorkspaceAsync();
        var meeting = await ReadAsync<MeetingResponse>(await client.PostAsJsonAsync($"{ws}/meetings",
            new StartMeetingRequest("KUP"), Json.Options, Ct), HttpStatusCode.Created);
        _vendor.Answer = (_, _) => Ok(body);

        await ShouldBeProblemAsync(await PostWavAsync(client, $"{ws}/meetings/{meeting.Id}/audio"), HttpStatusCode.ServiceUnavailable, "transcription_unavailable");
        await ShouldBeProblemAsync(await PostWavAsync(client, $"{ws}/voice/interpret/audio"), HttpStatusCode.ServiceUnavailable, "transcription_unavailable");
        await ShouldBeProblemAsync(await PostWavAsync(client, $"{ws}/voice/transcribe"), HttpStatusCode.ServiceUnavailable, "transcription_unavailable");
        (await UsageAsync(ws)).Sum(u => u.AudioSeconds).ShouldBe(seconds, "metered when the vendor took the audio");
    }

    [Theory]
    [InlineData(Html, "JSON")]
    [InlineData("[1]", "JSON")]
    [InlineData("""{"data":["whisper-large-v3",{"id":7},null]}""", "aren't available")]
    public async Task A_connection_whose_model_list_cannot_be_read_is_saved_unverified_not_a_500(string body, string error)
    {
        var (client, ws) = await WorkspaceAsync();
        _vendor.Answer = (_, _) => Ok(body);

        var saved = await ReadAsync<AiConnectionResponse>(await client.PostAsJsonAsync($"{ws}/ai/connections",
            new AddAiConnectionRequest(AiProviders.ScalewayId, OwnKey, UseFor: [AiCapability.MeetingProposals]), Json.Options, Ct), HttpStatusCode.Created);

        saved.Status.ShouldBe(AiConnectionStatus.Unverified);
        saved.LastError.ShouldNotBeNull().ShouldContain(error);
    }

    [Fact]
    public async Task An_upload_that_fails_is_the_senders_error_not_the_vendors()
    {
        var (_, ws) = await WorkspaceAsync();
        await using var scope = _app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<WorkspaceContext>().SetForSystem(await InDbAsync(db => WorkspaceIdAsync(db, ws)));

        await Should.ThrowAsync<IOException>(() => scope.ServiceProvider.GetRequiredService<VoiceService>()
            .TranscribeAsync(new TooLarge(), new VoiceTranscribeQuery { Language = "en" }, Ct));

        _vendor.Keys.ShouldBeEmpty();
    }

    [Theory]
    [MemberData(nameof(Unreadable))]
    public async Task Dictation_keeps_the_words_as_said_when_the_tidied_answer_is_malformed(string behaviour)
    {
        var (client, ws) = await WorkspaceAsync();
        _vendor.Answer = (r, ct) => r.RequestUri!.Host == "speech.test" ? Ok("""{"text":"the login page brakes"}""") : Behaves(behaviour)(r, ct);

        var dictated = await ReadAsync<VoiceTranscription>(await PostWavAsync(client, $"{ws}/voice/transcribe?tidy=true"));

        dictated.ShouldBe(new VoiceTranscription("the login page brakes", null));
    }

    // ---------------------------------------------------------------- helpers

    private static string Actions(params string[] actions) => $$"""{"kind":"operations","actions":[{{string.Join(',', actions)}}],"navigate":null}""";

    private static string Chat(string? content) => new JsonObject
    {
        ["choices"] = new JsonArray { new JsonObject { ["message"] = new JsonObject { ["content"] = content } } },
        ["usage"] = new JsonObject { ["prompt_tokens"] = 1000, ["completion_tokens"] = 500 },
    }.ToJsonString();

    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Behaves(string behaviour)
    {
        const string Good = """{"operation":"state","issue":"KUP-1","value":"done","confidence":1,"snippet":""}""";
        const string TextConfidence = """{"operation":"state","issue":"KUP-1","value":"done","confidence":"high","snippet":""}""";
        return behaviour switch
        {
            "401" => (_, _) => Status(HttpStatusCode.Unauthorized),
            "403" => (_, _) => Status(HttpStatusCode.Forbidden),
            "500" => (_, _) => Status(HttpStatusCode.InternalServerError),
            // What the client's own time limit throws.
            "timeout" => (_, _) => throw new Polly.Timeout.TimeoutRejectedException(),
            "hangs" => async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                throw new InvalidOperationException("Not reached.");
            }
            ,
            _ => (_, _) => Ok(behaviour switch
            {
                "fine" => Chat(Actions(Good)),
                "one bad action" => Chat(Actions(TextConfidence, Good, "7")),
                "html" => Html,
                "empty" => "",
                "list" => "[1]",
                "error" => """{"error":{"message":"overloaded"}}""",
                "text choices" => """{"choices":"none","usage":"none"}""",
                "no content" => Chat(null),
                "chatty" => Chat("Sure! I'd close KUP-1."),
                "cut off" => Chat("""{"kind":"operations","actions":[{"operation":"sta"""),
                "no actions" => Chat("{}"),
                "text actions" => Chat("""{"kind":"operations","actions":"close KUP-1"}"""),
                "text confidence" => Chat(Actions(TextConfidence)),
                "number issue" => Chat(Actions("""{"operation":"state","issue":1,"value":"done","confidence":1,"snippet":""}""")),
                "unknown operation" => Chat(Actions("""{"operation":"explode","issue":"KUP-1","value":"","confidence":1,"snippet":""}""")),
                _ => throw new ArgumentOutOfRangeException(nameof(behaviour), behaviour, null),
            }),
        };
    }

    private static Task<HttpResponseMessage> Status(HttpStatusCode status) =>
        Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("no") });

    private static Task<HttpResponseMessage> Ok(string body) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, body == Html ? "text/html" : "application/json"),
    });

    /// <summary>The module with the real extractor, in the workspace, asked by the voice feature.</summary>
    private async Task<AiAnswer<Extraction>> ExtractAsync(string ws, TimeSpan? timeout = null, WebApplicationFactory<Program>? app = null,
        CancellationToken? ct = null)
    {
        await using var scope = (app ?? _app).Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<WorkspaceContext>().SetForSystem(await InDbAsync(db => WorkspaceIdAsync(db, ws)));
        var extractor = services.GetRequiredService<IProposalExtractor>();
        var context = new ExtractionContext("en", MeetingType.Standup, [], [], [], [], "KUP-1 is done.");
        return await services.GetRequiredService<AiCalls>().RunAsync(AiCapability.MeetingProposals, "en", AiFeature.Voice,
            (route, token) => extractor.ExtractAsync(context, route, token), ct ?? Ct, timeout);
    }

    private async Task ConnectAsync(HttpClient client, string ws)
    {
        _vendor.Answer = (_, _) => Ok("""{"data":[{"id":"whisper-large-v3"},{"id":"deepseek-v4.1-flash"}]}""");
        await ReadAsync<AiConnectionResponse>(await client.PostAsJsonAsync($"{ws}/ai/connections",
            new AddAiConnectionRequest(AiProviders.ScalewayId, OwnKey, UseFor: [AiCapability.MeetingProposals]), Json.Options, Ct), HttpStatusCode.Created);
        _vendor.Answer = Behaves("fine");
        _vendor.Keys.Clear();
    }

    private async Task<T> InDbAsync<T>(Func<KuproDbContext, Task<T>> work)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>().CreateDbContextAsync(Ct);
        return await work(db);
    }

    private static Task<Guid> WorkspaceIdAsync(KuproDbContext db, string path)
    {
        var slug = path[(path.LastIndexOf('/') + 1)..];
        return db.Workspaces.Where(w => w.Slug == slug).Select(w => w.Id).SingleAsync(Ct);
    }

    private Task<List<MeetingUsage>> UsageAsync(string ws) => InDbAsync(async db =>
    {
        // No request workspace here: read past the tenant filter, matching on the id.
        var id = await WorkspaceIdAsync(db, ws);
        return await db.MeetingUsage.IgnoreQueryFilters([KuproDbContext.TenantFilter]).AsNoTracking().Where(u => u.WorkspaceId == id).ToListAsync(Ct);
    });

    /// <summary>A workspace with KUP-1; the second value is its API path.</summary>
    private async Task<(HttpClient Client, string Path)> WorkspaceAsync()
    {
        var (owner, workspace, _) = await NewWorkspaceAsync();
        var client = _app.CreateClient();
        client.DefaultRequestHeaders.Authorization = owner.DefaultRequestHeaders.Authorization;
        var path = $"/api/v1/workspaces/{workspace.Slug}";
        await ReadAsync<ProjectResponse>(await client.PostAsJsonAsync($"{path}/projects",
            new CreateProjectRequest("KUP", "Kupro"), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<IssueDetail>(await client.PostAsJsonAsync($"{path}/issues",
            new CreateIssueRequest("KUP", "Render delivery plan", State: IssueState.Todo), Json.Options, Ct), HttpStatusCode.Created);
        return (client, path);
    }

    private static Task<HttpResponseMessage> PostWavAsync(HttpClient client, string url)
    {
        // No WAV header, so the browser's byte rate: ten seconds.
        var body = new ByteArrayContent(new byte[320_000]);
        body.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        return client.PostAsync(url, body, Ct);
    }

    /// <summary>A month of its own, so no other test class's spend counts towards the daily ceiling.</summary>
    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2033, 1, 10, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>A request body over the size limit, as the server's own stream reports it.</summary>
    private sealed class TooLarge : MemoryStream
    {
        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken) =>
            throw new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge);
    }

    private sealed class FakeVendor : HttpMessageHandler
    {
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Answer { get; set; } =
            (_, _) => throw new InvalidOperationException("No call expected.");

        /// <summary>The key each call used, in order.</summary>
        public List<string?> Keys { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Keys.Add(request.Headers.Authorization?.Parameter);
            return Answer(request, cancellationToken);
        }
    }
}
