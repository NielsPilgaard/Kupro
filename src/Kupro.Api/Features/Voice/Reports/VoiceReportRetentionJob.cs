namespace Kupro.Api.Features.Voice.Reports;

/// <summary>Hourly: deletes voice reports within their 30 days, and reminds Kupro's inbox of unreviewed ones (task 059).</summary>
public sealed partial class VoiceReportRetentionJob(
    IServiceScopeFactory scopes, VoiceReportMetrics metrics, TimeProvider clock, ILogger<VoiceReportRetentionJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // First run a few minutes after start, past migrations, so frequent deploys can't keep pushing it back an hour.
        // A missed run alerts (kupro-voice-report-purge-silent).
        await Task.Delay(TimeSpan.FromMinutes(5), clock, stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
        do
        {
            await using var scope = scopes.CreateAsyncScope();
            var reports = scope.ServiceProvider.GetRequiredService<VoiceReportService>();
            try
            {
                var deleted = await reports.PurgeAsync(stoppingToken);
                metrics.Purged(clock.GetUtcNow());
                if (deleted > 0)
                {
                    LogPurged(logger, deleted);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogFailed(logger, ex);
            }

            try
            {
                await reports.RemindAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogReminderFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} voice reports or leftovers past their retention")]
    private static partial void LogPurged(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Voice report retention run failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Voice report reminder failed")]
    private static partial void LogReminderFailed(ILogger logger, Exception exception);
}
