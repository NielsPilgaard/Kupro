using Kupro.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Feedback;

/// <summary>Every 5 minutes: the hour's summaries and the daily emails of the sites' notification lists (task 079).</summary>
public sealed partial class FeedbackNotifyJob(
    IServiceScopeFactory scopes, TimeProvider clock, ILogger<FeedbackNotifyJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // After migrations; what waits is claimed by the next pass, so a pass missed by a deploy only delays it.
        await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5), clock);
        do
        {
            try
            {
                List<Guid> keys;
                await using (var scope = scopes.CreateAsyncScope())
                {
                    await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>()
                        .CreateDbContextAsync(stoppingToken);
                    keys = await FeedbackNotifications.PendingKeysAsync(db, stoppingToken);
                }

                foreach (var key in keys)
                {
                    // A scope per key: each is set to its own workspace.
                    await using var scope = scopes.CreateAsyncScope();
                    try
                    {
                        await scope.ServiceProvider.GetRequiredService<FeedbackNotifications>().SendDueAsync(key, stoppingToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        LogKeyFailed(logger, key, ex);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Feedback notification run failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Feedback notifications failed for key {KeyId}")]
    private static partial void LogKeyFailed(ILogger logger, Guid keyId, Exception exception);
}
