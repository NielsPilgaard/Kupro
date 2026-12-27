using System.Net;
using Kupro.Api.Features.Meetings;

namespace Kupro.Api.Features.Ai;

/// <summary>How a metered AI call ended. Each feature turns everything but <see cref="Answered"/> into its own fallback and wording.</summary>
public enum AiOutcome
{
    Answered,

    /// <summary>Neither the workspace nor this server has a model for the capability and language.</summary>
    NoModel,

    /// <summary>The vendor refused the workspace's own key, now or earlier. Kupro's key is never used instead (ADR-022).</summary>
    KeyRejected,

    /// <summary>The workspace used its hours this month (ADR-013).</summary>
    HoursSpent,

    /// <summary>The server-wide daily ceiling is reached: calls work again tomorrow.</summary>
    DailyCeiling,

    /// <summary>The caller's own time limit passed first.</summary>
    TimedOut,

    /// <summary>The vendor is down, too slow, refused Kupro's key, or answered with something that can't be read.</summary>
    Failed,
}

/// <param name="Value">Set only when <paramref name="Outcome"/> is <see cref="AiOutcome.Answered"/>.</param>
/// <param name="Model">The model that answered; null without an answer.</param>
public sealed record AiAnswer<T>(AiOutcome Outcome, T? Value = null, string? Model = null) where T : class;

/// <summary>What a call used, which the vendor bills whether or not the answer could be read.</summary>
public interface IMetered
{
    /// <summary>Null when no chat model was called.</summary>
    ModelUsage? Tokens => null;

    double AudioSeconds => 0;
}

/// <summary>
/// The vendor answered, but not with what was asked for. Carries what the call used, if the answer shows that a model ran.
/// The message never quotes the answer: it may hold what a person said.
/// </summary>
public sealed class AiAnswerException(string message, ModelUsage? tokens = null, double audioSeconds = 0, Exception? inner = null)
    : Exception(message, inner), IMetered
{
    public ModelUsage? Tokens => tokens;

    public double AudioSeconds => audioSeconds;
}

/// <summary>
/// The one way to call a metered model (task 083): picks the route, never Kupro's key for a workspace whose own was
/// refused (ADR-022), checks the budget (ADR-013), makes the call, meters it for the feature that asked, and marks a
/// refused key rejected. Whatever goes wrong at the vendor comes back as an outcome, so no feature loses what was said
/// (ADR-015 IMP-007).
/// </summary>
public sealed partial class AiCalls(AiRouter router, AiConnectionService connections, MeetingBudget budget, ILogger<AiCalls> logger)
{
    /// <summary>The error code for <see cref="AiOutcome.DailyCeiling"/>, the same in every feature.</summary>
    public const string DailyLimitCode = "ai_daily_limit";

    /// <param name="feature">Whose usage the call counts as.</param>
    /// <param name="call">Only the vendor call: whatever it throws counts as the vendor failing.</param>
    /// <param name="timeout">How long the caller waits, when that is shorter than <see cref="AiHttp.Timeout"/>.</param>
    public async Task<AiAnswer<T>> RunAsync<T>(AiCapability capability, string language, AiFeature feature,
        Func<ModelRoute, CancellationToken, Task<T>> call, CancellationToken ct, TimeSpan? timeout = null) where T : class, IMetered
    {
        if (await router.ResolveAsync(capability, language, ct) is not { } route)
        {
            return new(AiOutcome.NoModel);
        }

        if (route.Rejected)
        {
            return new(AiOutcome.KeyRejected);
        }

        if (!route.OwnKey && await budget.CheckAsync(ct) is var state and not BudgetState.Available)
        {
            return new(state == BudgetState.Ceiling ? AiOutcome.DailyCeiling : AiOutcome.HoursSpent);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeout is { } wait)
        {
            limit.CancelAfter(wait);
        }

        T answer;
        try
        {
            answer = await call(route.Route, limit.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            return new(AiOutcome.TimedOut);
        }
        catch (HttpRequestException ex) when (route.OwnKey && ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            await connections.RejectAsync(route.ConnectionId!.Value, $"{(int)ex.StatusCode!.Value} {ex.StatusCode}", ct);
            return new(AiOutcome.KeyRejected);
        }
        catch (Exception ex)
        {
            // Speech has no fallback, so what was said is gone; everything else falls back to keyword matching.
            LogFailed(logger, capability == AiCapability.Transcription ? LogLevel.Error : LogLevel.Warning, ex, capability, feature);
            if (ex is AiAnswerException unreadable)
            {
                await RecordAsync(unreadable, route, feature, ct);
            }

            return new(AiOutcome.Failed);
        }

        await RecordAsync(answer, route, feature, ct);
        return new(AiOutcome.Answered, answer, route.Route.Model);
    }

    private async Task RecordAsync(IMetered used, ResolvedAiRoute route, AiFeature feature, CancellationToken ct)
    {
        if (used.AudioSeconds > 0)
        {
            await budget.RecordAudioAsync(used.AudioSeconds, route, feature, ct);
        }

        if (used.Tokens is { } tokens)
        {
            await budget.RecordTokensAsync(tokens, route, feature, ct);
        }
    }

    [LoggerMessage(Message = "The {Capability} call for {Feature} failed")]
    private static partial void LogFailed(ILogger logger, LogLevel level, Exception exception, AiCapability capability, AiFeature feature);
}
