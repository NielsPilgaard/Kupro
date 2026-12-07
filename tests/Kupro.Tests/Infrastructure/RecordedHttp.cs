using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kupro.Tests.Infrastructure;

/// <summary>
/// HTTP traffic recorded from a source's sandbox (tasks/manual-steps.md, Import sandboxes) and replayed to its
/// connector. A request matches on method, path with query, and body; one that wasn't recorded gets a 404 and lands in
/// <see cref="Misses"/>, so a test can say what the connector asked for that the sandbox never answered.
/// </summary>
internal sealed partial class RecordedHttp : HttpMessageHandler
{
    private readonly Dictionary<string, RecordedExchange> _exchanges;

    private RecordedHttp(RecordedFixture fixture)
    {
        Fixture = fixture;
        _exchanges = fixture.Exchanges.ToDictionary(e => Key(e.Method, e.Path, e.Body), StringComparer.Ordinal);
    }

    public RecordedFixture Fixture { get; }

    public List<string> Misses { get; } = [];

    /// <summary>Loads <c>Features/Recorded/{name}.json</c> from the test output.</summary>
    public static RecordedHttp Load(string name) =>
        new(JsonSerializer.Deserialize<RecordedFixture>(File.ReadAllText(PathOf(name)), JsonSerializerOptions.Web)!);

    public static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "Features", "Recorded", name + ".json");

    public HttpClient Client() => new(this);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var path = request.RequestUri!.PathAndQuery;
        if (!_exchanges.TryGetValue(Key(request.Method.Method, path, body), out var exchange))
        {
            lock (Misses)
            {
                Misses.Add($"{request.Method} {path} {body}");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("Not recorded") };
        }

        var content = exchange.Base64 is { } bytes
            ? new ByteArrayContent(Convert.FromBase64String(bytes))
            : new ByteArrayContent(Encoding.UTF8.GetBytes(exchange.Text ?? ""));
        if (exchange.ContentType is { } type)
        {
            content.Headers.TryAddWithoutValidation("Content-Type", type);
        }

        return new HttpResponseMessage((HttpStatusCode)exchange.Status) { Content = content, RequestMessage = request };
    }

    private static string Key(string method, string path, string? body) => $"{method} {path}\n{body}";

    /// <summary>Wraps a real handler and keeps every exchange, to save as a fixture once the read is done.</summary>
    internal sealed class Recorder(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private readonly List<RecordedExchange> _exchanges = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);

            // Before sending: a redirect (attachments go to a signed media URL) rewrites the request's URI.
            var path = request.RequestUri!.PathAndQuery;
            var response = await base.SendAsync(request, cancellationToken);
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            var type = response.Content.Headers.ContentType?.ToString();
            var text = type is null || type.Contains("json", StringComparison.Ordinal) || type.StartsWith("text/", StringComparison.Ordinal);
            lock (_exchanges)
            {
                _exchanges.Add(new RecordedExchange(
                    request.Method.Method, path, body, (int)response.StatusCode, type,
                    text ? Encoding.UTF8.GetString(bytes) : null, text ? null : Convert.ToBase64String(bytes)));
            }

            // The connector reads the body again.
            var copy = new ByteArrayContent(bytes);
            foreach (var header in response.Content.Headers)
            {
                copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            response.Content = copy;
            return response;
        }

        /// <summary>
        /// Writes the fixture with every <paramref name="replace"/> key swapped for its value (plain, URL-encoded and
        /// JSON-escaped) and avatar hashes blanked: the fixture is public, the sandbox's people are not. Fails if a key
        /// survives. A throttled answer loses to the retry's, so replay doesn't back off forever.
        /// </summary>
        public void Save(string path, string site, DateTimeOffset recordedAt, IReadOnlyDictionary<string, string> replace)
        {
            static IEnumerable<(string From, string To)> Forms(string from, string to) =>
            [
                (from, to),
                (Uri.EscapeDataString(from), Uri.EscapeDataString(to)),
                (JsonEncodedText.Encode(from).Value, JsonEncodedText.Encode(to).Value),
                (JsonEncodedText.Encode(from, Indented.Encoder).Value, JsonEncodedText.Encode(to, Indented.Encoder).Value),
            ];
            var forms = replace.SelectMany(r => Forms(r.Key, r.Value)).DistinctBy(f => f.From).ToList();

            string Scrub(string? s)
            {
                if (s is null)
                {
                    return null!;
                }

                foreach (var (from, to) in forms)
                {
                    s = s.Replace(from, to, StringComparison.OrdinalIgnoreCase);
                }

                s = Gravatar().Replace(s, "${1}00000000000000000000000000000000");
                return Initials().Replace(s, "${1}SO-");
            }

            var exchanges = _exchanges
                .Select(e => e with { Path = Scrub(e.Path), Body = Scrub(e.Body), Text = Scrub(e.Text) })
                .OrderBy(e => e.Status is 429 or 503)
                .DistinctBy(e => Key(e.Method, e.Path, e.Body))
                .OrderBy(e => e.Path, StringComparer.Ordinal)
                .ThenBy(e => e.Body, StringComparer.Ordinal)
                .ToList();
            var json = JsonSerializer.Serialize(new RecordedFixture(Scrub(site), recordedAt, exchanges), Indented);
            var leak = forms.FirstOrDefault(f => json.Contains(f.From, StringComparison.OrdinalIgnoreCase)
                || exchanges.Any(e => $"{e.Path}\n{e.Body}\n{e.Text}".Contains(f.From, StringComparison.OrdinalIgnoreCase))).From;
            if (leak is not null)
            {
                throw new InvalidOperationException("A value meant to be scrubbed is still in the fixture.");
            }

            File.WriteAllText(path, json.ReplaceLineEndings("\n") + "\n");
        }
    }

    private static readonly JsonSerializerOptions Indented = new(JsonSerializerOptions.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [GeneratedRegex("(gravatar\\.com/avatar/)[0-9a-f]{32}", RegexOptions.IgnoreCase)]
    private static partial Regex Gravatar();

    [GeneratedRegex("(initials(?:/|%2F))[A-Z]{1,3}-", RegexOptions.IgnoreCase)]
    private static partial Regex Initials();
}

internal sealed record RecordedFixture(string Site, DateTimeOffset RecordedAt, List<RecordedExchange> Exchanges);

/// <summary>One request and its answer; the body is <see cref="Text"/> for JSON and text, else <see cref="Base64"/>.</summary>
internal sealed record RecordedExchange(string Method, string Path, string? Body, int Status, string? ContentType, string? Text, string? Base64);
