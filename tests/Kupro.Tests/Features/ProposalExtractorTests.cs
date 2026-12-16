using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Kupro.Api.Features.Meetings;

namespace Kupro.Tests.Features;

/// <summary>
/// The LLM extractor against a canned chat completion. Failure modes found in the ADR-015 extraction model spike: a
/// model padding the JSON schema with whitespace until the timeout, and values wrapped in quotes.
/// </summary>
public sealed class ProposalExtractorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ExtractionContext Context = new("en", MeetingType.Standup,
        [new IssueHint("KUP-15", "Dark mode for the board", "backlog", null)], ["Sofie Larsen"], ["Sprint 15"], [], "Dark mode is two days.");

    [Fact]
    public async Task Request_caps_output_and_names_the_meeting_type()
    {
        var model = new FakeModel("""{"actions":[]}""");

        await Extractor(model).ExtractAsync(Context, Ct);

        model.Request!["max_tokens"]!.GetValue<int>().ShouldBeGreaterThan(0);
        model.Request.AsObject().ContainsKey("reasoning_effort").ShouldBeFalse();
        var context = JsonNode.Parse(model.Request["messages"]![1]!["content"]!.GetValue<string>())!;
        context["type"]!.GetValue<string>().ShouldBe("standup");
    }

    [Fact]
    public async Task Configured_reasoning_effort_is_sent_and_a_language_route_inherits_it()
    {
        var model = new FakeModel("""{"actions":[]}""");
        var route = new ModelRoute
        {
            Endpoint = "https://llm.test/v1",
            Model = "test-model",
            ApiKey = "test",
            ReasoningEffort = "low",
            Languages = { ["en"] = new ModelRoute { Model = "english-model", EuroPerMillionInputTokens = 1, EuroPerMillionOutputTokens = 1 } },
        };

        // The router picks the language's route (ADR-015 decision 4); the extractor sends what it is given.
        await Extractor(model, route.For("en")).ExtractAsync(Context, Ct);

        model.Request!["model"]!.GetValue<string>().ShouldBe("english-model");
        model.Request["reasoning_effort"]!.GetValue<string>().ShouldBe("low");
    }

    [Fact]
    public async Task Output_cut_off_at_the_token_cap_gives_no_proposals()
    {
        var model = new FakeModel("""{"actions":[{"confidence":1,"issue":"KUP-15","operation":"estimate","snippet":"two days","value":     """);

        (await Extractor(model).ExtractAsync(Context, Ct)).Actions.ShouldBeEmpty();
    }

    [Fact]
    public async Task Quoted_values_are_unwrapped()
    {
        var model = new FakeModel("""{"actions":[{"confidence":0.9,"issue":"KUP-15","operation":"state","snippet":"done","value":"\"done\""}]}""");

        var action = (await Extractor(model).ExtractAsync(Context, Ct)).Actions.ShouldHaveSingleItem();

        action.Operation.ShouldBe(ProposalOperation.State);
        action.Value.ShouldBe("done");
    }

    [Fact]
    public async Task The_model_may_propose_a_title_and_quotes_inside_it_stay()
    {
        var model = new FakeModel("""{"actions":[{"confidence":0.9,"issue":"KUP-15","operation":"title","snippet":"rename","value":"Remove \"beta\""}]}""");

        var action = (await Extractor(model).ExtractAsync(Context, Ct)).Actions.ShouldHaveSingleItem();

        (action.Operation, action.Value).ShouldBe((ProposalOperation.Title, "Remove \"beta\""));
        model.Request!["response_format"]!.ToJsonString().ShouldContain("\"title\"");
    }

    [Theory]
    [InlineData(ProposalOperation.Title, "‘Dark mode’, please", "Dark mode")]
    [InlineData(ProposalOperation.Title, "'Fix the user's login'", "Fix the user's login")]
    [InlineData(ProposalOperation.Title, "'Beta' og 'Gamma'", "'Beta' og 'Gamma'")]
    [InlineData(ProposalOperation.Title, "‘Beta’ og ‘Gamma’", "‘Beta’ og ‘Gamma’")]
    [InlineData(ProposalOperation.Comment, "Check again, please", "Check again, please")]
    public void Quotes_around_the_whole_value_and_thanks_after_a_title_come_off(ProposalOperation operation, string said, string value) =>
        ProposalValues.Heard(operation, said).ShouldBe(value);

    [Theory]
    [InlineData("Omdøb KUP-12 til Mørk tilstand på mobilen.", "Mørk tilstand på mobilen")]
    [InlineData("Okay, vi omdøber KUP-12 til Opdater til .NET 11. Og så videre.", "Opdater til .NET 11")]
    [InlineData("Let's rename KUP-12 to Dark mode, please", "Dark mode")]
    [InlineData("Rename KUP-12 to \"Dark mode\".", "Dark mode")]
    [InlineData("rename kup-12 to Move KUP-4 to done", "Move KUP-4 to done")]
    [InlineData("Rename KUP-12 to \"Search. Results\"", "Search. Results")]
    [InlineData("Rename KUP-12 to \"Why?\"", "Why?")]
    [InlineData("Not that one. Rename KUP-12 to Dark mode", "Dark mode")]
    public async Task Keywords_rename_by_key_and_verb_and_read_nothing_else_in_the_title(string said, string title)
    {
        var action = (await new KeywordProposalExtractor().ExtractAsync(Context with { Utterance = said }, Ct)).Actions.ShouldHaveSingleItem();

        (action.Operation, action.IssueReference, action.Value).ShouldBe((ProposalOperation.Title, "KUP-12", title));
    }

    [Theory]
    [InlineData("That title is misleading")]
    [InlineData("Titlen på KUP-12 er dårlig")]
    [InlineData("Rename the login bug to Safari login")]
    [InlineData("Don't rename KUP-12 to Dark mode")]
    [InlineData("Don't ever rename KUP-12 to Dark mode")]
    [InlineData("I don't think we should ever rename KUP-12 to Dark mode")]
    [InlineData("Should we rename KUP-12 to Dark mode")]
    [InlineData("Rename KUP-12 to Dark mode?")]
    [InlineData("Rename KUP-12 to \"Dark mode\"?")]
    [InlineData("Skal vi omdøbe KUP-12 til Mørk tilstand")]
    [InlineData("KUP-12 should be called Dark mode")]
    public async Task Keywords_ignore_talk_about_titles(string said) =>
        (await new KeywordProposalExtractor().ExtractAsync(Context with { Utterance = said }, Ct)).Actions.ShouldBeEmpty();

    private static BoundExtractor Extractor(FakeModel model, ModelRoute? route = null) =>
        new(new OpenAiProposalExtractor(new OneClient(model)),
            route ?? new ModelRoute { Endpoint = "https://llm.test/v1", Model = "test-model", ApiKey = "test" });

    /// <summary>The extractor with the route the router would have resolved.</summary>
    private sealed record BoundExtractor(OpenAiProposalExtractor Inner, ModelRoute Route)
    {
        public Task<Extraction> ExtractAsync(ExtractionContext context, CancellationToken ct) => Inner.ExtractAsync(context, Route, ct);
    }

    private sealed class OneClient(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    [Fact]
    public async Task Token_usage_comes_from_the_response_including_cached_input()
    {
        var model = new FakeModel("""{"actions":[]}""",
            JsonNode.Parse("""{"prompt_tokens":1969,"completion_tokens":257,"prompt_tokens_details":{"cached_tokens":750}}"""));

        var usage = (await Extractor(model).ExtractAsync(Context, Ct)).Usage.ShouldNotBeNull();

        usage.ShouldBe(new ModelUsage(1969, 750, 257));
    }

    [Fact]
    public async Task Without_usage_in_the_response_tokens_are_estimated_from_the_text()
    {
        var model = new FakeModel("""{"actions":[]}""");

        var usage = (await Extractor(model).ExtractAsync(Context, Ct)).Usage.ShouldNotBeNull();

        usage.InputTokens.ShouldBeGreaterThan(100);
        usage.OutputTokens.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void Audio_length_is_read_from_the_wav_header()
    {
        // 16 kHz mono 16-bit, the browser's format: 32,000 bytes a second. 1.5 s of silence.
        var samples = 24_000;
        var wav = new byte[44 + samples * 2];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(wav, 0);
        BitConverter.GetBytes(36 + samples * 2).CopyTo(wav, 4);
        Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(wav, 8);
        BitConverter.GetBytes(16).CopyTo(wav, 16);
        BitConverter.GetBytes((short)1).CopyTo(wav, 20);
        BitConverter.GetBytes((short)1).CopyTo(wav, 22);
        BitConverter.GetBytes(16_000).CopyTo(wav, 24);
        BitConverter.GetBytes(32_000).CopyTo(wav, 28);
        BitConverter.GetBytes((short)2).CopyTo(wav, 32);
        BitConverter.GetBytes((short)16).CopyTo(wav, 34);
        Encoding.ASCII.GetBytes("data").CopyTo(wav, 36);
        BitConverter.GetBytes(samples * 2).CopyTo(wav, 40);

        Wav.Seconds(wav).ShouldBe(1.5);
        Wav.Seconds(new byte[64_000]).ShouldBe(2, "no header: the browser's byte rate");
    }

    [Theory]
    [InlineData("Danske tekster af Nicolai Winther", true)]
    [InlineData(" Undertekster af Amara.org-fællesskabet", true)]
    [InlineData("Subtitles by the Amara.org community", true)]
    [InlineData("Thanks for watching!", true)]
    [InlineData("Tak fordi du så med.", true)]
    [InlineData("flyt KUP-12 til næste sprint", false)]
    [InlineData("thanks, move KUP-3 to done", false)]
    [InlineData("tekster på login-siden er forkerte", false)]
    public void A_subtitle_credit_whisper_hears_in_silence_is_nothing_said(string text, bool noise) =>
        WhisperNoise.IsNoise(text).ShouldBe(noise);

    [Theory]
    [InlineData("Kupro, Kupro, Kupro, Kupro, Kupro", true)]
    [InlineData("Mette.", true)]
    [InlineData(",", true)]
    [InlineData("Danske tekster af Jesper Buhl", true)]
    [InlineData("Fjern Mette fra KUP 15", false)]
    [InlineData("sæt kub 12 i gang", false)]
    public void Whisper_repeating_its_hint_on_noise_is_nothing_said(string text, bool noise) =>
        WhisperNoise.IsNoise(text, "KUP, KCM, Kupro, Mette Ærtebjerg, Søren Kjærgaard").ShouldBe(noise);

    private sealed class FakeModel(string content, JsonNode? usage = null) : HttpMessageHandler
    {
        public JsonNode? Request { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var completion = new JsonObject
            {
                ["choices"] = new JsonArray { new JsonObject { ["message"] = new JsonObject { ["content"] = content } } },
                ["usage"] = usage,
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(completion.ToJsonString(), Encoding.UTF8, "application/json"),
            };
        }
    }
}
