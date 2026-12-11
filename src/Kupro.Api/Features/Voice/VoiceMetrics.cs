using System.Diagnostics.Metrics;

namespace Kupro.Api.Features.Voice;

/// <summary>
/// Which reader read each voice command, and why (task 048): the share the offline reader leaves to the model is the
/// gap to close. Counts only, never the words said. Singleton.
/// </summary>
public sealed class VoiceMetrics
{
    private readonly Counter<long> _reads;

    public VoiceMetrics(IMeterFactory meters, IHostEnvironment environment)
    {
        // The API's own meter, which ServiceDefaults exports.
        var meter = meters.Create(environment.ApplicationName);
        _reads = meter.CreateCounter<long>("kupro.voice.reads", "{command}", "Voice commands read, by reader and why");
    }

    /// <param name="reader"><c>offline</c> or <c>model</c>: which reading was used.</param>
    /// <param name="why">
    /// <c>clear</c> (offline read it), <c>unsure</c> or <c>not_understood</c> (offline asked the model), <c>mode</c>
    /// (<see cref="VoiceReaderMode"/> chose), <c>no_model</c>, <c>budget</c>, <c>refused</c>, <c>timeout</c> or
    /// <c>failed</c>.
    /// </param>
    public void Read(string reader, string why) => _reads.Add(1, new("reader", reader), new("why", why));
}
