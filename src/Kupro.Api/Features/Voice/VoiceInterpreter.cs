using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Kupro.Api.Features.Meetings;
using Microsoft.Extensions.Options;

namespace Kupro.Api.Features.Voice;

/// <summary>
/// Everything the interpreter knows when it reads one push-to-talk utterance. Stable parts first, so the vendor's prompt
/// cache can reuse them (ADR-015 IMP-006).
/// </summary>
/// <param name="Projects">"KEY: Name" for each project in the workspace.</param>
/// <param name="Project">Key of the project on screen, if any.</param>
/// <param name="CurrentIssue">The issue on screen: what "this one" means.</param>
/// <param name="Today">The workspace's date, for "next Monday" and the like; null in tests that don't need it.</param>
/// <param name="Recent">The speaker's own changes by voice in the last few minutes, newest first: what "den også" and
/// "the same for" point at. Null when there are none.</param>
public sealed record VoiceContext(
    string Language,
    IReadOnlyList<string> Projects,
    IReadOnlyList<string> Members,
    IReadOnlyList<string> Sprints,
    IReadOnlyList<IssueHint> Issues,
    string? Project,
    IssueHint? CurrentIssue,
    string Utterance,
    DateOnly? Today = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<RecentChange>? Recent = null);

/// <summary>One change the speaker made by voice a moment ago.</summary>
/// <param name="Said">The words they said for it.</param>
/// <param name="Issue">The changed issue's key.</param>
/// <param name="Change">What changed: <c>updated: state, assignee</c>, <c>commented</c>, <c>created</c>.</param>
public sealed record RecentChange(string Said, string Issue, string Change);

/// <summary>A place heard in the utterance, before it is checked against the workspace. Empty strings mean "not said".</summary>
/// <param name="Sprint"><c>next</c>, <c>current</c> or a sprint name.</param>
public sealed record HeardTarget(VoiceView View, string Issue, string Project, string Assignee, string Sprint);

/// <param name="Usage">Null when no model was called, so nothing is metered.</param>
/// <param name="Unsure">
/// The offline reader left words it couldn't place or matched a title only in part: <see cref="VoiceReaderMode.OfflineFirst"/>
/// asks the model.
/// </param>
public sealed record VoiceReading(VoiceKind Kind, IReadOnlyList<ExtractedAction> Actions, HeardTarget? Navigate, ModelUsage? Usage,
    bool Unsure = false);

/// <param name="Usage">Null when no model was called.</param>
public sealed record TidyResult(string Text, ModelUsage? Usage);

/// <summary>
/// Reads push-to-talk utterances and tidies dictation with a chat model (the <c>voice-commands</c> capability, ADR-022).
/// Which model, where and with whose key comes from <see cref="Ai.AiRouter"/>. An interface because it is an external
/// system that tests replace.
/// </summary>
public interface IVoiceInterpreter
{
    Task<VoiceReading> InterpretAsync(VoiceContext context, ModelRoute route, CancellationToken ct);

    /// <summary>The same words with spelling and punctuation fixed. The caller checks that nothing else changed.</summary>
    Task<TidyResult> TidyAsync(string text, string language, ModelRoute route, CancellationToken ct);
}

/// <summary>Chat completion with a JSON schema: the meeting operations plus navigation (task 036).</summary>
public sealed class OpenAiVoiceInterpreter(IHttpClientFactory clients, IOptions<VoiceOptions>? options = null) : IVoiceInterpreter
{
    private readonly string _reasoningEffort = (options?.Value ?? new VoiceOptions()).ReasoningEffort;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>A short utterance needs little room; the cap stops a model that pads the schema until the timeout.</summary>
    private const int MaxTokens = 2000;

    private static readonly JsonNode Schema = JsonNode.Parse("""
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["kind", "actions", "navigate"],
          "properties": {
            "kind": { "type": "string", "enum": ["operations", "navigate", "none"] },
            "actions": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["operation", "issue", "value", "confidence", "snippet"],
                "properties": {
                  "operation": { "type": "string", "enum": ["state", "sprint", "assignee", "estimate", "comment", "createIssue", "title", "createSprint"] },
                  "issue": { "type": "string" },
                  "value": { "type": "string" },
                  "confidence": { "type": "number" },
                  "snippet": { "type": "string" }
                }
              }
            },
            "navigate": {
              "type": "object",
              "additionalProperties": false,
              "required": ["view", "issue", "project", "assignee", "sprint"],
              "properties": {
                "view": { "type": "string", "enum": ["none", "issue", "myIssues", "list", "board", "sprints", "plan", "newIssue", "settings", "aiSettings", "imports", "newImport", "members", "newProject", "time", "teamTime"] },
                "issue": { "type": "string" },
                "project": { "type": "string" },
                "assignee": { "type": "string" },
                "sprint": { "type": "string" }
              }
            }
          }
        }
        """)!;

    private static readonly JsonNode TidySchema = JsonNode.Parse("""
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["text"],
          "properties": { "text": { "type": "string" } }
        }
        """)!;

    public async Task<VoiceReading> InterpretAsync(VoiceContext context, ModelRoute route, CancellationToken ct)
    {
        var (content, usage) = await CompleteAsync(route, Prompt, JsonSerializer.Serialize(context, Json), "voice", Schema, ct);
        if (Parse(content) is not JsonObject reading)
        {
            return new VoiceReading(VoiceKind.None, [], null, usage);
        }

        var kind = reading["kind"]?.GetValue<string>() switch
        {
            "operations" => VoiceKind.Operations,
            "navigate" => VoiceKind.Navigate,
            _ => VoiceKind.None,
        };
        var actions = reading["actions"] is JsonArray list
            ? list.OfType<JsonObject>()
                .Select(a => (Op: Enum.TryParse<ProposalOperation>(a["operation"]?.GetValue<string>(), true, out var op) ? op : (ProposalOperation?)null, A: a))
                .Where(x => x.Op is not null)
                .Select(x => new ExtractedAction(
                    x.Op!.Value,
                    x.A["issue"]?.GetValue<string>() ?? "",
                    x.A["value"]?.GetValue<string>() is { } value ? ProposalValues.Heard(x.Op!.Value, value) : null,
                    Math.Clamp(x.A["confidence"]?.GetValue<double>() ?? 0, 0, 1),
                    x.A["snippet"]?.GetValue<string>() ?? ""))
                .ToList()
            : [];
        HeardTarget? target = null;
        if (reading["navigate"] is JsonObject nav
            && Enum.TryParse<VoiceView>(nav["view"]?.GetValue<string>(), true, out var view))
        {
            string Field(string name) => nav[name]?.GetValue<string>().Trim() ?? "";
            target = new HeardTarget(view, Field("issue"), Field("project"), Field("assignee"), Field("sprint"));
        }

        return new VoiceReading(kind, actions, target, usage);
    }

    public async Task<TidyResult> TidyAsync(string text, string language, ModelRoute route, CancellationToken ct)
    {
        var user = JsonSerializer.Serialize(new { language, text }, Json);
        var (content, usage) = await CompleteAsync(route, TidyPrompt, user, "tidy", TidySchema, ct);
        return new TidyResult(Parse(content)?["text"]?.GetValue<string>().Trim() ?? text, usage);
    }

    private async Task<(string? Content, ModelUsage Usage)> CompleteAsync(ModelRoute route, string system, string user, string name,
        JsonNode schema, CancellationToken ct)
    {
        var payload = new JsonObject
        {
            ["model"] = route.Model,
            ["temperature"] = 0,
            ["max_tokens"] = MaxTokens,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = user },
            },
            ["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject { ["name"] = name, ["strict"] = true, ["schema"] = schema.DeepClone() },
            },
        };
        if (!string.IsNullOrWhiteSpace(route.ReasoningEffort))
        {
            payload["reasoning_effort"] = _reasoningEffort;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{route.Endpoint!.TrimEnd('/')}/chat/completions")
        {
            Content = JsonContent.Create(payload),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", route.ApiKey);
        using var response = await AiHttp.Client(clients, route).SendAsync(request, ct);
        await AiHttp.EnsureSuccessAsync(response, ct);
        var completion = await response.Content.ReadFromJsonAsync<JsonObject>(ct);
        var content = completion?["choices"]?[0]?["message"]?["content"]?.GetValue<string>();
        return (content, OpenAiProposalExtractor.Usage(completion?["usage"], system.Length + user.Length, content?.Length ?? 0));
    }

    /// <summary>Null when the output was cut off or isn't JSON: nothing understood rather than a failed request.</summary>
    private static JsonNode? Parse(string? content)
    {
        try
        {
            return content is null ? null : JsonNode.Parse(content);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private const string Prompt = """
        You are the voice control of an issue tracker. A person pressed a button and said one short thing, in Danish or
        English, often mixed ("sæt den til done"), transcribed by speech recognition that may mishear words and names.
        The user message is JSON: the language, the workspace's projects ("KEY: Name"), its people, the sprints of the
        project on screen, issues (key, title, state, assignee; keys that were said are included from any project), the
        project and the issue on screen ("this one", "den her", "it"), the utterance, and maybe "recent": the speaker's own
        changes by voice in the last few minutes, newest first (what they said, the issue, what changed). "Den også",
        "samme for", "that one too" and "it" with nothing on screen point at the newest recent change's issue; the issue
        on screen still wins for "den her" and "this one". A word that sounds like a listed key, name, sprint or issue
        title is probably that one, misheard.
        Decide what the utterance asks for, exactly one kind:
        - "operations": change issues. Operations and their value:
          - state: backlog, todo, inProgress, inReview, done or canceled. "klar"/"ready" is inReview; "genåbn"/"reopen"
            is todo; "luk"/"close"/"løst"/"resolved" is done; "drop"/"aflys"/"annullér" is canceled.
          - sprint: next, current, none, or a sprint name. Out of the sprint ("ud af sprintet", "out of the sprint") is
            two actions: sprint none and state backlog.
          - assignee: a person's full name as listed, me, or none. Never pick one of two people with the same first name:
            return kind none instead.
          - estimate: hours, e.g. "16" (a day is 8 hours, a week 40)
          - comment: the note to add, word for word, in the utterance's language
          - createIssue: the new issue's title, word for word with a capital first letter
          - title: an existing issue's new title ("omdøb", "rename", "skal hedde"), word for word: everything after
            "til"/"to", also "og"/"and" and words that would be a command on their own. Only when the new title is said.
          - createSprint: a new sprint when one is asked for ("lav et nyt sprint", "create a new sprint"; a remark about
            "the new sprint" is none): the first day as YYYY-MM-DD when one
            is said, from today in the input ("next Monday"); a year or month alone is "2027" or "2027-03"; else "". "issue"
            is the project key when another project than the one on screen is named, else "". The name and length
            follow the project's sprints.
          "issue" is the issue key when one is said or meant ("this one" is the issue on screen; "it"/"den" after an
          earlier change is that change's issue), otherwise the words used for it ("login-fejlen"); for createIssue it is
          the project key when another project than the one on screen is named, else "". "snippet" quotes the words
          that triggered the action. "confidence" is 0-1: below 0.8 when the issue or the change is not certain.
        - "navigate": open a place. view: issue (with its key), myIssues (only the speaker's own), list or board (with a
          project key, and optionally a person's full name as assignee; board only when a board is said, so "vis Idas
          opgaver" and "filter by Ida" are list with assignee "Ida Holm"), sprints (optionally sprint: next or current), plan, newIssue
          (a new issue asked for without a title, "opret en opgave i kundeportalen": opens the empty form, with the
          project key when another project than the one on screen is named), settings (the workspace's), aiSettings (AI
          hours and key), imports (the list), newImport (bring in a project from Jira, Trello, a CSV file or the like,
          also "gå til importér projekt"),
          members (who is here, inviting people), newProject (the empty form), time (the person's own hours), teamTime
          (everyone's hours). "How do I ...?" opens the page where that is done.
        - "none": anything else: chat, things the tracker can't do, a change for an issue not in this workspace.
        A question or a negation never changes anything: "er WEB-3 færdig?", "should we close WEB-3?", "WEB-3 er ikke
        færdig", "don't close WEB-3" are none (a question about one issue may navigate to it).
        Fill unused fields with "" and use view "none" unless kind is navigate. Never invent keys, names or URLs, but use
        an issue key the person says even when it is not listed; it is checked afterwards.
        Examples, with projects "WEB: Website" and "APP: Mobilapp", people Jonas Berg and Ida Holm, WEB on screen:
        - "markér APP-2 som færdig" → operations: state APP-2 done
        - "den her er klar" (WEB-40 on screen) → operations: state WEB-40 inReview
        - "tag eksport-fejlen ud af sprintet" → operations: sprint "eksport-fejlen" none; state "eksport-fejlen" backlog
        - "giv WEB-8 til Jonas og sæt den i gang" → operations: assignee WEB-8 "Jonas Berg"; state WEB-8 inProgress
        - "I'll take the export bug" → operations: assignee "the export bug" me
        - "estimér WEB-4 til en halv dag" → operations: estimate WEB-4 "4"
        - "skriv på WEB-9: vi venter på kunden" → operations: comment WEB-9 "vi venter på kunden"
        - "new bug in the mobile app: the upload button is gone" → operations: createIssue issue "APP" value "The upload button is gone"
        - "lad os lave et nyt sprint for 2027" → operations: createSprint issue "" value "2027"
        - "new sprint for the mobile app starting March 1st" (today 2027-02-10) → operations: createSprint issue "APP" value "2027-03-01"
        - "det nye sprint starter på mandag" → none
        - "omdøb WEB-5 til Flyt fakturaer til arkiv" → operations: title WEB-5 "Flyt fakturaer til arkiv" (nothing else)
        - "change the title of the export bug to Export fails on large files" → operations: title "the export bug" "Export fails on large files"
        - "titlen på WEB-5 er dårlig" → none
        - "vis Idas opgaver på boardet" → navigate: board WEB, assignee "Ida Holm"
        - "er WEB-3 færdig?" → navigate: issue WEB-3
        - "hvordan får jeg vores Trello-board herind?" → navigate: newImport
        - "where do I invite a colleague?" → navigate: members
        - "lad være med at lukke WEB-3" → none
        - "sæt den også i gang", nothing on screen, recent newest "giv WEB-8 til Jonas" on WEB-8 → operations: state WEB-8 inProgress
        """;

    private const string TidyPrompt = """
        You fix dictated text. Correct spelling, capitalisation and punctuation only. Keep every word, its order and its
        meaning; never add, drop, reorder or replace words, and never change the language. Keep Markdown as it is.
        The user message is JSON with the language and the text. Return the fixed text.
        """;
}

/// <summary>
/// Offline reader for Danish and English commands (<see cref="VoiceReader"/>), used when no model serves
/// <c>voice-commands</c>, the workspace's key was refused, Kupro's AI budget is spent, or the model read nothing.
/// </summary>
public sealed class KeywordVoiceInterpreter
{
    public Task<VoiceReading> InterpretAsync(VoiceContext context, CancellationToken ct) => Task.FromResult(VoiceReader.Read(context));
}
