#:project ../src/Kupro.Api/Kupro.Api.csproj
#:property NoWarn=$(NoWarn);CA1050;CA2007;CA1303;CA1305;CA1307;CA1308;CA1310;CA1849;CA1031;CA2000;CA1852;CA1001;CA5394;IDE0005;IL2026;IL3050
#:property TreatWarningsAsErrors=false
#:property PublishAot=false
// Speech-to-text eval (ADR-015 IMP-001): the same Danish/English clips through several transcription vendors, scored for
// word and character error rate, issue keys heard, latency and cost. Audio and transcripts stay in notes/ (gitignored).
//
//   dotnet run scripts/stt-eval.cs -- --fetch-fleurs 60          # once: 60 Danish FLEURS test clips (CC BY 4.0)
//   dotnet run scripts/stt-eval.cs -- notes/voice-eval.env:whisper-large-v3 notes/syvai.env notes/corti.env
//   dotnet run scripts/stt-eval.cs -- notes/syvai.env:hviske-7,hviske-7-plus --hint --limit 20
//
// A vendor is an env file, optionally followed by :model,model (else KUPRO_STT_MODELS, else KUPRO_VOICE_EVAL_MODEL):
//   OpenAI-compatible (Scaleway, syv.ai): KUPRO_VOICE_EVAL_ENDPOINT, KUPRO_VOICE_EVAL_KEY
//   Corti: KUPRO_STT_KIND=corti, KUPRO_STT_CORTI_CLIENT_ID, KUPRO_STT_CORTI_CLIENT_SECRET,
//          KUPRO_STT_CORTI_TENANT (default base), KUPRO_STT_CORTI_ENVIRONMENT (default eu)
//   Optional: KUPRO_STT_EURO_PER_MINUTE or KUPRO_STT_PRICES=model=€,model=€ (for the cost column), KUPRO_STT_LANGUAGES=da (skip English, e.g. for Hviske)
// Corpora: every folder in notes/stt-eval/ with a references.tsv (file, lang, text), and notes/voice-recordings/ read
// against the script in tests/Kupro.Tests/Voice/corpus/recordings.md. --corpus <dir> picks one.
// --hint sends the fixture's keys and names (OpenAI `prompt`, Corti keyterms): task 048's transcription-hint question.
// If Kupro.Api.exe is locked by `aspire run`, add --property:OutDir=<temp dir>.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kupro.Api.Features.Meetings;

var root = FindRoot();
var evalDir = Path.Combine(root, "notes", "stt-eval");
string[] valued = ["--fetch-fleurs", "--corpus", "--limit"];
// Absent → null; present without a value → an error, never the default (a bare --limit must not run every clip).
string? Flag(string name) => Array.IndexOf(args, name) is var at && at < 0 ? null
    : at + 1 < args.Length && !args[at + 1].StartsWith("--", StringComparison.Ordinal) ? args[at + 1]
    : throw new ArgumentException($"{name} needs a value.");
var positional = args.Where((a, i) => !a.StartsWith("--", StringComparison.Ordinal) && (i == 0 || !valued.Contains(args[i - 1]))).ToList();

if (Flag("--fetch-fleurs") is { } fetch)
{
    await FetchFleursAsync(Path.Combine(evalDir, "fleurs-da"), int.Parse(fetch, CultureInfo.InvariantCulture));
    if (positional.Count == 0)
    {
        return;
    }
}

var hint = args.Contains("--hint");
var limit = Flag("--limit") is { } l ? int.Parse(l, CultureInfo.InvariantCulture) : int.MaxValue;
var clips = LoadCorpora(Flag("--corpus")).Take(limit).ToList();
if (clips.Count == 0)
{
    throw new InvalidOperationException("No clips: run with --fetch-fleurs 60, or record notes/voice-recordings/ (recordings.md).");
}

if (positional.Count == 0)
{
    throw new InvalidOperationException("Name at least one vendor env file, e.g. notes/voice-eval.env:whisper-large-v3.");
}

// Fixture keys and names from recordings.md: what a workspace would send as a hint.
const string HintText = "KUP, KCM, Kupro, Søren Kjærgaard, Mette Ærtebjerg, Anne-Marie Holm, Anna Lund, Anna Bech, Sprint 49, Sprint 50, Safari, CSV, onboarding";
var engines = positional.SelectMany(spec => Engine.From(root, spec)).ToList();
if (engines.GroupBy(e => e.Name).FirstOrDefault(g => g.Count() > 1) is { } twice)
{
    throw new InvalidOperationException($"Two vendors are both named {twice.Key}: rename one env file so their results stay apart.");
}

Console.WriteLine($"{clips.Count} clips ({string.Join(", ", clips.GroupBy(c => c.Corpus).Select(g => $"{g.Key} {g.Count()}"))}), hint {(hint ? "on" : "off")}");

using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
var results = new ConcurrentBag<Result>();
foreach (var engine in engines)
{
    Console.WriteLine($"Running {engine.Name}...");
    var mine = clips.Where(c => engine.Languages.Contains(c.Lang)).ToList();
    await Parallel.ForEachAsync(mine, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (clip, ct) =>
    {
        var audio = await File.ReadAllBytesAsync(clip.Path, ct);
        var sw = Stopwatch.StartNew();
        string? text = null, error = null;
        try
        {
            text = (await engine.TranscribeAsync(http, audio, Path.GetFileName(clip.Path), clip.Lang, hint ? HintText : null, ct)).Trim();
            // Production's filter, hint included, so the score is what a command would read.
            text = WhisperNoise.IsNoise(text, hint ? HintText : null) ? "" : text;
        }
        catch (Exception ex)
        {
            error = ex.Message.ReplaceLineEndings(" ");
        }

        results.Add(new Result(engine.Name, clip, text ?? "", error, sw.ElapsedMilliseconds, Audio.Seconds(audio, clip.Path)));
    });
}

var rows = results.GroupBy(r => (r.Engine, r.Clip.Corpus)).Select(g => Summary.Of(g.Key.Engine, g.Key.Corpus, g.ToList(),
        engines.First(e => e.Name == g.Key.Engine).EuroPerMinute))
    .OrderBy(s => s.Corpus, StringComparer.Ordinal).ThenBy(s => s.Wer).ToList();
var table = new StringBuilder();
table.AppendLine(CultureInfo.InvariantCulture, $"| Corpus | Vendor:model | Clips | WER | CER | Keys heard | Empty | Errors | p50 ms | p95 ms | €/audio hour |");
table.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");
foreach (var s in rows)
{
    table.AppendLine(CultureInfo.InvariantCulture,
        $"| {s.Corpus} | {s.Engine} | {s.Clips} | {s.Wer:P1} | {s.Cer:P1} | {s.Keys} | {s.Empty} | {s.Errors} | {s.P50} | {s.P95} | {s.EuroPerHour} |");
}

Console.WriteLine();
Console.WriteLine(table);

var report = new StringBuilder();
report.AppendLine(CultureInfo.InvariantCulture, $"# Speech-to-text eval {DateTime.Now:yyyy-MM-dd HH:mm}");
report.AppendLine();
report.AppendLine(CultureInfo.InvariantCulture, $"Hint {(hint ? "on" : "off")}. WER and CER after lower-casing and removing punctuation; numbers are not spelled out, so \"3\" against \"tre\" counts as an error for every vendor.");
report.AppendLine();
report.Append(table);
foreach (var clip in results.GroupBy(r => r.Clip.Path).OrderByDescending(g => g.Max(r => r.Wer)))
{
    var first = clip.First().Clip;
    report.AppendLine();
    report.AppendLine(CultureInfo.InvariantCulture, $"## {first.Corpus}/{Path.GetFileName(first.Path)} ({first.Lang})");
    report.AppendLine();
    report.AppendLine(CultureInfo.InvariantCulture, $"- **Said**: {first.Reference}");
    foreach (var r in clip.OrderBy(r => r.Engine, StringComparer.Ordinal))
    {
        report.AppendLine(CultureInfo.InvariantCulture, $"- {r.Engine} ({r.Wer:P0}): {(r.Error is null ? r.Text : "ERROR " + r.Error)}");
    }
}

Directory.CreateDirectory(evalDir);
var stamp = $"report-{DateTime.Now:yyyyMMdd-HHmmss}{(hint ? "-hint" : "")}";
var file = Path.Combine(evalDir, $"{stamp}.md");
for (var n = 2; File.Exists(file); n++)
{
    file = Path.Combine(evalDir, $"{stamp}-{n}.md");
}

await File.WriteAllTextAsync(file, report.ToString());
Console.WriteLine($"Per-clip transcripts: {file}");

IEnumerable<Clip> LoadCorpora(string? only)
{
    var dirs = only is not null ? [Path.GetFullPath(only)]
        : (Directory.Exists(evalDir) ? Directory.GetDirectories(evalDir) : []).Append(Path.Combine(root, "notes", "voice-recordings"));
    foreach (var dir in dirs.Where(Directory.Exists))
    {
        var name = Path.GetFileName(dir);
        var tsv = Path.Combine(dir, "references.tsv");
        var references = File.Exists(tsv)
            ? File.ReadLines(tsv).Select(line => line.Split('\t')).Where(p => p.Length >= 3)
                .ToDictionary(p => Path.GetFileNameWithoutExtension(p[0]), p => (Lang: p[1], Text: p[2]))
            : RecordingScript(Path.Combine(root, "tests", "Kupro.Tests", "Voice", "corpus", "recordings.md"));
        foreach (var path in Directory.GetFiles(dir).Where(Audio.IsAudio).Order(StringComparer.Ordinal))
        {
            if (references.TryGetValue(Path.GetFileNameWithoutExtension(path), out var reference))
            {
                yield return new Clip(name, path, reference.Lang, reference.Text);
            }
        }
    }
}

// recordings.md rows: | da-01 | Markér KCM-1 som færdig. | screen | expected |
static Dictionary<string, (string Lang, string Text)> RecordingScript(string path) => File.ReadLines(path)
    .Select(line => Regex.Match(line, @"^\|\s*((da|en)-\d+)\s*\|\s*([^|]+?)\s*\|"))
    .Where(m => m.Success)
    .ToDictionary(m => m.Groups[1].Value, m => (m.Groups[2].Value, m.Groups[3].Value));

// FLEURS (google/fleurs, CC BY 4.0): read Wikipedia sentences. The test archive is ~520 MB; the download stops once it
// has the first `count` clips.
static async Task FetchFleursAsync(string dir, int count)
{
    const string Base = "https://huggingface.co/datasets/google/fleurs/resolve/main/data/da_dk/";
    Directory.CreateDirectory(dir);
    using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
    var transcripts = (await http.GetStringAsync(Base + "test.tsv")).Split('\n').Select(l => l.Split('\t')).Where(p => p.Length > 2)
        .GroupBy(p => p[1]).ToDictionary(g => g.Key, g => g.First()[2].Trim());
    await using var archive = await http.GetStreamAsync(Base + "audio/test.tar.gz");
    await using var gzip = new GZipStream(archive, CompressionMode.Decompress);
    using var tar = new TarReader(gzip);
    var lines = new List<string>();
    while (lines.Count < count && await tar.GetNextEntryAsync() is { } entry)
    {
        var name = Path.GetFileName(entry.Name);
        if (entry.DataStream is null || !transcripts.TryGetValue(name, out var text))
        {
            continue;
        }

        await entry.ExtractToFileAsync(Path.Combine(dir, name), overwrite: true);
        lines.Add($"{name}\tda\t{text}");
    }

    await File.WriteAllLinesAsync(Path.Combine(dir, "references.tsv"), lines);
    await File.WriteAllTextAsync(Path.Combine(dir, "LICENSE.txt"), "FLEURS (Conneau et al., 2022), https://huggingface.co/datasets/google/fleurs, CC BY 4.0.\n");
    Console.WriteLine($"{lines.Count} FLEURS Danish clips in {dir}");
}

static string FindRoot()
{
    for (var dir = Directory.GetCurrentDirectory(); dir is not null; dir = Path.GetDirectoryName(dir))
    {
        // notes/ is gitignored, so a fresh checkout has none yet: found by tracked files instead.
        if (File.Exists(Path.Combine(dir, "AGENTS.md")) && File.Exists(Path.Combine(dir, "scripts", "stt-eval.cs")))
        {
            return dir;
        }
    }

    throw new InvalidOperationException("Run from the Kupro repository.");
}

record Clip(string Corpus, string Path, string Lang, string Reference);

record Result(string Engine, Clip Clip, string Text, string? Error, long Ms, double? Seconds)
{
    public double Wer => Error is not null ? 1 : Score.Distance(Score.Words(Clip.Reference), Score.Words(Text)) / (double)Math.Max(1, Score.Words(Clip.Reference).Length);
}

record Summary(string Engine, string Corpus, int Clips, double Wer, double Cer, string Keys, int Empty, int Errors, long P50, long P95, string EuroPerHour)
{
    public static Summary Of(string engine, string corpus, List<Result> rs, decimal? euroPerMinute)
    {
        // Corpus-level rates: errors over all reference words, so long clips weigh more (the usual WER).
        var refWords = rs.Sum(r => Score.Words(r.Clip.Reference).Length);
        var wordErrors = rs.Sum(r => r.Error is not null ? Score.Words(r.Clip.Reference).Length : Score.Distance(Score.Words(r.Clip.Reference), Score.Words(r.Text)));
        var refChars = rs.Sum(r => Score.Chars(r.Clip.Reference).Length);
        var charErrors = rs.Sum(r => r.Error is not null ? Score.Chars(r.Clip.Reference).Length : Score.Distance(Score.Chars(r.Clip.Reference), Score.Chars(r.Text)));
        var expectedKeys = rs.Sum(r => Score.Keys(r.Clip.Reference).Count);
        var heardKeys = rs.Sum(r => Score.Keys(r.Clip.Reference).Intersect(Score.Keys(r.Text)).Count());
        var ms = rs.Select(r => r.Ms).Order().ToList();
        return new Summary(engine, corpus, rs.Count, (double)wordErrors / Math.Max(1, refWords), (double)charErrors / Math.Max(1, refChars),
            expectedKeys == 0 ? "–" : $"{heardKeys}/{expectedKeys}", rs.Count(r => r.Error is null && r.Text.Length == 0), rs.Count(r => r.Error is not null),
            Pct(ms, 0.5), Pct(ms, 0.95), euroPerMinute is { } price ? (price * 60).ToString("0.00", CultureInfo.InvariantCulture) : "–");
    }

    private static long Pct(List<long> ms, double p) => ms.Count == 0 ? 0 : ms[(int)Math.Min(ms.Count - 1, Math.Ceiling(p * ms.Count) - 1)];
}

static partial class Score
{
    public static string[] Words(string text) => Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public static string[] Chars(string text) => Normalize(text).Replace(" ", "", StringComparison.Ordinal).Select(c => c.ToString()).ToArray();

    /// <summary>KUP-3, "kup 3" and "Kup-3" all count as KUP-3; "kup tre" does not (the reader's job, not the vendor's).</summary>
    public static HashSet<string> Keys(string text) =>
        KeyPattern().Matches(text).Select(m => $"{m.Groups[1].Value.ToUpperInvariant()}-{m.Groups[2].Value}").ToHashSet();

    public static int Distance<T>(T[] a, T[] b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var above = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (EqualityComparer<T>.Default.Equals(a[i - 1], b[j - 1]) ? 0 : 1));
                diagonal = above;
            }
        }

        return row[b.Length];
    }

    private static string Normalize(string text) =>
        Spaces().Replace(NotWord().Replace(text.Normalize(NormalizationForm.FormC).ToLower(CultureInfo.GetCultureInfo("da-DK")), " "), " ").Trim();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NotWord();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\b(KUP|KCM)[\s-]?(\d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex KeyPattern();
}

static class Audio
{
    private static readonly string[] Extensions = [".wav", ".m4a", ".mp4", ".mp3", ".ogg", ".webm", ".flac", ".opus"];

    public static bool IsAudio(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static string Mime(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".wav" => "audio/wav",
        ".m4a" or ".mp4" => "audio/mp4",
        ".mp3" => "audio/mpeg",
        ".ogg" or ".opus" => "audio/ogg",
        ".webm" => "audio/webm",
        ".flac" => "audio/flac",
        _ => "application/octet-stream",
    };

    /// <summary>Length from a WAV header or an MP4 mvhd box; null for other formats (no cost then).</summary>
    public static double? Seconds(byte[] audio, string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".wav")
        {
            return Wav.Seconds(audio);
        }

        if (ext is ".m4a" or ".mp4" && audio.AsSpan().IndexOf("mvhd"u8) is var at and > 0 && at + 24 < audio.Length)
        {
            var v1 = audio[at + 4] == 1;
            var scaleAt = at + (v1 ? 24 : 16);
            var timescale = BigEndian(audio, scaleAt, 4);
            var duration = BigEndian(audio, scaleAt + 4, v1 ? 8 : 4);
            return timescale > 0 ? (double)duration / timescale : null;
        }

        return null;
    }

    private static long BigEndian(byte[] b, int at, int length)
    {
        long value = 0;
        for (var i = 0; i < length && at + i < b.Length; i++)
        {
            value = (value << 8) | b[at + i];
        }

        return value;
    }
}

abstract class Engine
{
    public required string Name { get; init; }
    public decimal? EuroPerMinute { get; init; }
    public string[] Languages { get; init; } = ["da", "en"];

    public abstract Task<string> TranscribeAsync(HttpClient http, byte[] audio, string fileName, string language, string? hint, CancellationToken ct);

    /// <summary>"notes/syvai.env:hviske-7,hviske-7-plus" → one engine per model. The key stays with its file's endpoint.</summary>
    public static IEnumerable<Engine> From(string root, string spec)
    {
        var colon = spec.IndexOf(':', spec.Length > 2 && spec[1] == ':' ? 2 : 0);
        var path = Path.Combine(root, colon < 0 ? spec : spec[..colon]);
        var env = File.ReadLines(path).Select(l => l.Split('=', 2)).Where(p => p.Length == 2 && !p[0].TrimStart().StartsWith('#'))
            .ToDictionary(p => p[0].Trim(), p => p[1].Trim());
        string Need(string name) => env.GetValueOrDefault(name) is { Length: > 0 } v ? v : throw new InvalidOperationException($"{path} has no {name}.");
        var vendor = Path.GetFileNameWithoutExtension(path);
        var price = env.GetValueOrDefault("KUPRO_STT_EURO_PER_MINUTE") is { Length: > 0 } p ? decimal.Parse(p, CultureInfo.InvariantCulture) : (decimal?)null;
        // KUPRO_STT_PRICES=model=0.008,other-model=0.024: € per audio minute when a vendor's models differ.
        var prices = (env.GetValueOrDefault("KUPRO_STT_PRICES") ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2)).ToDictionary(pair => pair[0], pair => (decimal?)decimal.Parse(pair[1], CultureInfo.InvariantCulture));
        var languages = env.GetValueOrDefault("KUPRO_STT_LANGUAGES") is { Length: > 0 } langs ? langs.Split(',', StringSplitOptions.TrimEntries) : ["da", "en"];
        if (env.GetValueOrDefault("KUPRO_STT_KIND") == "corti")
        {
            return [new Corti(Need("KUPRO_STT_CORTI_CLIENT_ID"), Need("KUPRO_STT_CORTI_CLIENT_SECRET"),
                env.GetValueOrDefault("KUPRO_STT_CORTI_TENANT") is { Length: > 0 } t ? t : "base",
                env.GetValueOrDefault("KUPRO_STT_CORTI_ENVIRONMENT") is { Length: > 0 } e ? e : "eu")
            { Name = $"{vendor}:symphony", EuroPerMinute = price, Languages = languages }];
        }

        var models = colon >= 0 ? spec[(colon + 1)..] : env.GetValueOrDefault("KUPRO_STT_MODELS") is { Length: > 0 } m ? m : Need("KUPRO_VOICE_EVAL_MODEL");
        return models.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(model =>
            new OpenAiCompatible(Need("KUPRO_VOICE_EVAL_ENDPOINT"), Need("KUPRO_VOICE_EVAL_KEY"), model)
            { Name = $"{vendor}:{model}", EuroPerMinute = prices.GetValueOrDefault(model) ?? price, Languages = languages }).ToList();
    }
}

/// <summary>The production request (OpenAiSpeechToText): model, language, json; plus `prompt` with --hint.</summary>
sealed class OpenAiCompatible(string endpoint, string key, string model) : Engine
{
    public override async Task<string> TranscribeAsync(HttpClient http, byte[] audio, string fileName, string language, string? hint, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(audio) { Headers = { ContentType = new MediaTypeHeaderValue(Audio.Mime(fileName)) } }, "file", fileName },
            { new StringContent(model), "model" },
            { new StringContent(language), "language" },
            { new StringContent("json"), "response_format" },
        };
        if (hint is not null)
        {
            form.Add(new StringContent(hint), "prompt");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{endpoint.TrimEnd('/')}/audio/transcriptions") { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"{(int)response.StatusCode}: {body[..Math.Min(300, body.Length)]}");
        }

        return JsonNode.Parse(body)?["text"]?.GetValue<string>() ?? "";
    }
}

/// <summary>
/// Corti batch (docs.corti.ai/stt/transcripts): OAuth client credentials, then interaction → recording → transcript, and
/// the interaction deleted after. Three calls, so its latency is not what the live WebSocket would give.
/// </summary>
sealed class Corti(string clientId, string secret, string tenant, string environment) : Engine
{
    private readonly SemaphoreSlim _lock = new(1);
    private string? _token;
    private DateTime _expires;

    public override async Task<string> TranscribeAsync(HttpClient http, byte[] audio, string fileName, string language, string? hint, CancellationToken ct)
    {
        var api = $"https://api.{environment}.corti.app/v2";
        var interaction = (await SendAsync(http, HttpMethod.Post, $"{api}/interactions/",
            JsonContent.Create(new { encounter = new { identifier = Guid.NewGuid().ToString(), status = "planned", type = "first_consultation" } }), ct))
            ?["interactionId"]?.GetValue<string>() ?? throw new InvalidOperationException("No interactionId.");
        try
        {
            var recording = (await SendAsync(http, HttpMethod.Post, $"{api}/interactions/{interaction}/recordings/",
                new ByteArrayContent(audio) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } }, ct))
                ?["recordingId"]?.GetValue<string>() ?? throw new InvalidOperationException("No recordingId.");
            var body = new JsonObject { ["recordingId"] = recording, ["primaryLanguage"] = language };
            if (hint is not null)
            {
                body["keyterms"] = new JsonObject { ["terms"] = new JsonArray(hint.Split(", ").Select(t => (JsonNode)new JsonObject { ["term"] = t }).ToArray()) };
            }

            var transcript = await SendAsync(http, HttpMethod.Post, $"{api}/interactions/{interaction}/transcripts/", JsonContent.Create(body), ct);
            for (var i = 0; transcript?["status"]?.GetValue<string>() == "processing" && i < 60; i++)
            {
                await Task.Delay(1000, ct);
                transcript = await SendAsync(http, HttpMethod.Get, $"{api}/interactions/{interaction}/transcripts/{transcript["id"]}", null, ct);
            }

            switch (transcript?["status"]?.GetValue<string>())
            {
                case "failed":
                    throw new InvalidOperationException("Corti transcript failed.");
                case "processing":
                    // Unfinished is an error, not a transcript that heard nothing.
                    throw new TimeoutException("Corti transcript still processing after 60 s.");
            }

            return string.Join(" ", transcript?["transcripts"]?.AsArray().Select(t => t?["text"]?.GetValue<string>()?.Trim()) ?? []);
        }
        finally
        {
            try
            {
                await SendAsync(http, HttpMethod.Delete, $"{api}/interactions/{interaction}", null, CancellationToken.None);
            }
            // The DELETE may renew the token, and a failed renewal throws too (InvalidOperationException, JsonException).
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException
                                           or System.Text.Json.JsonException)
            {
                // Best effort, and never at the cost of the transcript; the ID lets the owner delete it by hand.
                Console.Error.WriteLine($"Corti interaction {interaction} not deleted: {ex.Message.ReplaceLineEndings(" ")}");
            }
        }
    }

    private async Task<JsonNode?> SendAsync(HttpClient http, HttpMethod method, string url, HttpContent? content, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(http, ct));
        request.Headers.Add("Tenant-Name", tenant);
        using var response = await http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"{method} {new Uri(url).AbsolutePath} {(int)response.StatusCode}: {body[..Math.Min(300, body.Length)]}");
        }

        return body.Length == 0 ? null : JsonNode.Parse(body);
    }

    // Tokens last 300 s: renewed a minute early, one request at a time.
    private async Task<string> TokenAsync(HttpClient http, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (_token is null || DateTime.UtcNow > _expires)
            {
                using var response = await http.PostAsync($"https://auth.{environment}.corti.app/realms/{tenant}/protocol/openid-connect/token",
                    new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["client_id"] = clientId,
                        ["client_secret"] = secret,
                        ["grant_type"] = "client_credentials",
                        ["scope"] = "openid",
                    }), ct);
                var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
                _token = json?["access_token"]?.GetValue<string>() ?? throw new InvalidOperationException($"Corti token: {(int)response.StatusCode}");
                _expires = DateTime.UtcNow.AddSeconds((json["expires_in"]?.GetValue<int>() ?? 300) - 60);
            }

            return _token;
        }
        finally
        {
            _lock.Release();
        }
    }
}
