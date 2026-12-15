using System.Diagnostics.Metrics;

namespace Kupro.Api.Features.Voice.Reports;

/// <summary>How often people send a failed voice command, and how reports end (task 059). Counts only, never the words. Singleton.</summary>
public sealed class VoiceReportMetrics
{
    private readonly Counter<long> _reports;

    public VoiceReportMetrics(IMeterFactory meters, IHostEnvironment environment)
    {
        var meter = meters.Create(environment.ApplicationName);
        _reports = meter.CreateCounter<long>("kupro.voice.reports", "{report}", "Voice reports, by trigger and outcome");
    }

    /// <param name="trigger">What went wrong.</param>
    /// <param name="outcome"><c>sent</c>, <c>withdrawn</c> (by the person), <c>closed</c> (by an operator) or <c>expired</c>.</param>
    public void Count(VoiceReportTrigger trigger, string outcome) =>
        _reports.Add(1, new("trigger", System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(trigger.ToString())), new("outcome", outcome));
}
