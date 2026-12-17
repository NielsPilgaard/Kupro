namespace Kupro.Api.Features.Voice;

/// <summary>Which reader turns an utterance into changes (task 048). The voice eval decides the default.</summary>
public enum VoiceReaderMode
{
    /// <summary>The offline reader, and the model only for what it can't read: fast and free for clear commands.</summary>
    OfflineFirst,

    /// <summary>The model for every utterance, with the offline reader as the floor.</summary>
    Model,

    /// <summary>The offline reader only, never a model call.</summary>
    Offline,
}

public sealed class VoiceOptions
{
    public const string Section = "Voice";

    public VoiceReaderMode Reader { get; set; } = VoiceReaderMode.OfflineFirst;

    /// <summary>
    /// Sent in place of the route's effort, only to a route that has one (so the endpoint takes the field). A voice command
    /// has a 3 s budget: thinking costs seconds and tokens and, on the eval, no accuracy.
    /// </summary>
    public string ReasoningEffort { get; set; } = "none";

    /// <summary>
    /// How long a command waits for the model before it uses the offline reading. Shorter than the AI client's own cap
    /// (<see cref="Meetings.AiHttp.Timeout"/>): a person holding the button waits, and a slow provider is common.
    /// </summary>
    public TimeSpan ModelTimeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Send the workspace's project keys and people's names to speech-to-text as its <c>prompt</c>, so "KCM" and
    /// Danish names are spelled right (task 048 §4). Off until the recordings show it helps: Whisper can echo a
    /// prompt on near-silence.
    /// </summary>
    public bool TranscriptionHint { get; set; }
}
