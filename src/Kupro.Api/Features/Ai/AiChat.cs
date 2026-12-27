using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Kupro.Api.Features.Meetings;

namespace Kupro.Api.Features.Ai;

/// <summary>One question to a chat model that answers with JSON.</summary>
/// <param name="Name">The schema's name in the request.</param>
/// <param name="MaxTokens">Stops a model that pads the schema with whitespace until the timeout (ADR-015 IMP-007).</param>
/// <param name="ReasoningEffort">Null sends nothing.</param>
public sealed record ChatRequest(string Name, string System, string User, JsonNode Schema, int MaxTokens, string? ReasoningEffort);

/// <summary>
/// The OpenAI-compatible chat completion with a JSON schema that meetings and voice share, and the reading of the changes
/// in the answer. An answer that can't be read throws <see cref="AiAnswerException"/>.
/// </summary>
public static class AiChat
{
    private const int CharsPerToken = 4;

    /// <param name="read">Turns the answer into a value; a missing or mistyped field may throw, as <c>GetValue</c> does.</param>
    public static async Task<(T Answer, ModelUsage Usage)> AskAsync<T>(IHttpClientFactory clients, ModelRoute route, ChatRequest ask,
        Func<JsonObject, T> read, CancellationToken ct)
    {
        var payload = new JsonObject
        {
            ["model"] = route.Model,
            ["temperature"] = 0,
            ["max_tokens"] = ask.MaxTokens,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = ask.System },
                new JsonObject { ["role"] = "user", ["content"] = ask.User },
            },
            ["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject { ["name"] = ask.Name, ["strict"] = true, ["schema"] = ask.Schema.DeepClone() },
            },
        };
        if (!string.IsNullOrWhiteSpace(ask.ReasoningEffort))
        {
            payload["reasoning_effort"] = ask.ReasoningEffort;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{route.Endpoint!.TrimEnd('/')}/chat/completions")
        {
            Content = JsonContent.Create(payload),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", route.ApiKey);
        using var response = await AiHttp.Client(clients, route).SendAsync(request, ct);
        var completion = await AiHttp.ReadJsonAsync(response, ct);
        var usage = completion["usage"] as JsonObject;
        if (Content(completion) is not { } content)
        {
            // Without a message or a token count, nothing shows that a model ran.
            throw new AiAnswerException("The response has no message.", usage is null ? null : Usage(usage, ask, 0));
        }

        var used = Usage(usage, ask, content.Length);
        try
        {
            return (read(JsonNode.Parse(content)!.AsObject()), used);
        }
        catch (Exception ex) when (AiHttp.IsMalformed(ex))
        {
            // Cut off at the token limit, not JSON, or not the schema's types.
            throw new AiAnswerException($"The \"{ask.Name}\" answer can't be read.", used, inner: ex);
        }
    }

    /// <summary>
    /// The changes heard. One that can't be read (an unknown operation, a field of the wrong type) is skipped; when none
    /// can, the answer is malformed.
    /// </summary>
    public static List<ExtractedAction> Actions(JsonNode? node)
    {
        var list = (node ?? throw new FormatException("The answer has no actions.")).AsArray();
        var actions = list.Select(Action).OfType<ExtractedAction>().ToList();
        return actions.Count > 0 || list.Count == 0 ? actions : throw new FormatException("None of the actions can be read.");
    }

    private static ExtractedAction? Action(JsonNode? node)
    {
        try
        {
            return node is JsonObject a && Enum.TryParse<ProposalOperation>(a["operation"]?.GetValue<string>(), true, out var operation)
                ? new ExtractedAction(
                    operation,
                    a["issue"]?.GetValue<string>() ?? "",
                    a["value"]?.GetValue<string>() is { } value ? ProposalValues.Heard(operation, value) : null,
                    Math.Clamp(a["confidence"]?.GetValue<double>() ?? 0, 0, 1),
                    a["snippet"]?.GetValue<string>() ?? "")
                : null;
        }
        catch (Exception ex) when (AiHttp.IsMalformed(ex))
        {
            return null;
        }
    }

    private static string? Content(JsonObject completion) =>
        completion["choices"] is JsonArray { Count: > 0 } choices && choices[0] is JsonObject choice && choice["message"] is JsonObject message
            && message["content"] is JsonValue content && content.TryGetValue<string>(out var text)
            ? text
            : null;

    /// <summary>
    /// The response's token counts. Without them (not every OpenAI-compatible vendor sends <c>usage</c>), an estimate
    /// at four characters a token, so the budget still moves.
    /// </summary>
    private static ModelUsage Usage(JsonObject? usage, ChatRequest ask, int outputChars)
    {
        static long? Read(JsonNode? node) => node is JsonValue value && value.TryGetValue<long>(out var n) ? n : null;
        var input = Read(usage?["prompt_tokens"]);
        var output = Read(usage?["completion_tokens"]);
        var cached = Read((usage?["prompt_tokens_details"] as JsonObject)?["cached_tokens"]) ?? 0;
        return input is null || output is null
            ? new ModelUsage((ask.System.Length + ask.User.Length) / CharsPerToken, 0, Math.Max(outputChars / CharsPerToken, 1))
            : new ModelUsage(input.Value, Math.Min(cached, input.Value), output.Value);
    }
}
