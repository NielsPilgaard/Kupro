using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Options;

namespace Kupro.BackupAgent;

/// <summary>
/// Dead-man's-switch heartbeats (ADR-016) to ping URLs (Healthchecks.io): the vendor alerts on a
/// failure ping and on a missing ping. A request to the URL is a success, the URL plus
/// <see cref="HeartbeatOptions.FailSuffix"/> a failure. There is no "degraded", so Degraded pings as a
/// success with the reason in the body; Degraded issues still show in the console and status.json.
/// A failed send only logs: a broken alerting vendor must never stop a backup.
/// </summary>
public sealed class Heartbeats(IHttpClientFactory httpClientFactory, IOptions<HeartbeatOptions> options, ILogger<Heartbeats> logger)
{
    public enum Kind
    {
        Wal,
        Backup,
        Drill,
        Verify,
    }

    private readonly ConcurrentDictionary<Kind, (DateTimeOffset At, Health Result)> _lastSent = new();

    private string Target(Kind kind) => kind switch
    {
        Kind.Wal => options.Value.Wal,
        Kind.Backup => options.Value.Backup,
        Kind.Drill => options.Value.Drill,
        _ => options.Value.Verify,
    };

    public bool IsConfigured(Kind kind) => !string.IsNullOrWhiteSpace(Target(kind));

    public (DateTimeOffset At, Health Result)? LastSent(Kind kind) => _lastSent.TryGetValue(kind, out var last) ? last : null;

    public async Task SendAsync(Kind kind, Health result, string? reason, TimeSpan? took, CancellationToken cancellationToken)
    {
        if (!IsConfigured(kind))
        {
            return;
        }

        try
        {
            var target = Target(kind).Trim();
            var url = result == Health.Unhealthy ? target + options.Value.FailSuffix : target;
            var body = took is { } t ? $"{result}: {reason} (took {t.TotalSeconds:0.#} s)" : $"{result}: {reason}";
            using var response = await httpClientFactory.CreateClient().PostAsync(url, new StringContent(body, Encoding.UTF8, "text/plain"), cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Heartbeat {Kind} returned {Status}", kind, (int)response.StatusCode);
                return;
            }

            _lastSent[kind] = (DateTimeOffset.UtcNow, result);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not send heartbeat {Kind}", kind);
        }
    }
}
