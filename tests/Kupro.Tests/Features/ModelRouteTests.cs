using Kupro.Api.Features.Meetings;

namespace Kupro.Tests.Features;

/// <summary>A language route (ADR-015 decision 4) takes Kupro's key and rates only where they belong.</summary>
public sealed class ModelRouteTests
{
    private static ModelRoute Server(ModelRoute da) => new()
    {
        Endpoint = "https://api.scaleway.test/v1",
        Model = "whisper-large-v3",
        ApiKey = "scaleway-key",
        EuroPerAudioMinute = 0.003m,
        Languages = { ["da"] = da },
    };

    [Fact]
    public void Another_vendor_never_gets_the_default_key_or_rates()
    {
        var da = Server(new ModelRoute { Endpoint = "https://api.hviske.test/v1", Model = "hviske-7" }).For("da");

        da.ApiKey.ShouldBeNull();
        da.EuroPerAudioMinute.ShouldBeNull();
        da.IsConfigured.ShouldBeFalse();
    }

    [Fact]
    public void Another_vendor_with_its_own_key_but_no_rates_is_not_configured()
    {
        var da = Server(new ModelRoute { Endpoint = "https://api.hviske.test/v1", Model = "hviske-7", ApiKey = "hviske-key" }).For("da");

        da.IsConfigured.ShouldBeFalse();
    }

    [Fact]
    public void Another_vendor_with_its_own_key_and_rates_uses_them()
    {
        var da = Server(new ModelRoute
        {
            Endpoint = "https://api.hviske.test/v1",
            Model = "hviske-7",
            ApiKey = "hviske-key",
            EuroPerAudioMinute = 0.01m,
        }).For("da");

        da.IsConfigured.ShouldBeTrue();
        da.ApiKey.ShouldBe("hviske-key");
        da.EuroPerAudioMinute.ShouldBe(0.01m);
    }

    [Fact]
    public void Another_vendor_priced_only_in_tokens_is_not_configured_for_speech()
    {
        var da = Server(new ModelRoute
        {
            Endpoint = "https://api.hviske.test/v1",
            Model = "hviske-7",
            ApiKey = "hviske-key",
            EuroPerMillionInputTokens = 0.1m,
        }).For("da");

        da.IsConfigured.ShouldBeFalse("its audio would be metered at zero");
    }

    [Fact]
    public void Another_model_on_the_same_vendor_keeps_the_key_but_needs_its_own_rates()
    {
        var unpriced = Server(new ModelRoute { Model = "whisper-large-v3-turbo" }).For("da");
        var priced = Server(new ModelRoute { Model = "whisper-large-v3-turbo", EuroPerAudioMinute = 0.002m }).For("da");

        unpriced.IsConfigured.ShouldBeFalse();
        unpriced.EuroPerAudioMinute.ShouldBeNull();
        priced.ApiKey.ShouldBe("scaleway-key");
        priced.EuroPerAudioMinute.ShouldBe(0.002m);
    }

    [Fact]
    public void Same_vendor_and_model_inherits_everything()
    {
        var da = Server(new ModelRoute { ReasoningEffort = "low" }).For("da");

        da.ApiKey.ShouldBe("scaleway-key");
        da.EuroPerAudioMinute.ShouldBe(0.003m);
        da.ReasoningEffort.ShouldBe("low");
    }

    [Fact]
    public void A_language_without_a_route_gets_the_default() =>
        Server(new ModelRoute()).For("en").ApiKey.ShouldBe("scaleway-key");
}
