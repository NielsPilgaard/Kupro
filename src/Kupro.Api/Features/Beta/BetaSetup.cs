using System.Threading.RateLimiting;
using Kupro.Api.Common;
using Kupro.Api.Data;
using Kupro.Api.Features.Operators;
using Microsoft.EntityFrameworkCore;

namespace Kupro.Api.Features.Beta;

/// <summary>The private beta and the operator backoffice (task 040): services, the site's CORS rule and the waitlist's rate limit.</summary>
public static class BetaSetup
{
    /// <summary>CORS policy: only the public site may post the waitlist form.</summary>
    public const string SiteCors = "site";

    /// <summary>Rate limit on the anonymous waitlist endpoints, per client address.</summary>
    public const string WaitlistRateLimit = "waitlist";

    public static IHostApplicationBuilder AddKuproBeta(this IHostApplicationBuilder builder)
    {
        var section = builder.Configuration.GetSection(BetaOptions.Section);
        builder.Services.Configure<BetaOptions>(section);
        var options = section.Get<BetaOptions>() ?? new BetaOptions();

        builder.Services.AddScoped<IEntitlements, Entitlements>();
        builder.Services.AddScoped<BetaService>();
        builder.Services.AddScoped<OperatorService>();
        builder.Services.AddSingleton<BetaMail>();
        builder.Services.AddScoped<HoursGrants>();
        builder.Services.AddScoped<HoursRequestService>();
        builder.Services.AddScoped<OperatorHoursService>();
        builder.Services.AddSingleton<HoursMail>();
        builder.Services.AddHostedService<BetaRetentionJob>();

        // No site URL (self-hosted): no origin is allowed, so the form only works from the API's own origin.
        builder.Services.AddCors(cors => cors.AddPolicy(SiteCors, policy =>
        {
            if (options.SiteUrl is { Length: > 0 } site)
            {
                policy.WithOrigins(site.TrimEnd('/')).WithMethods(HttpMethods.Post).WithHeaders("Content-Type");
            }
        }));

        builder.Services.AddRateLimiter(limiter =>
        {
            limiter.OnRejected = (context, ct) =>
            {
                context.HttpContext.Response.ContentType = "application/problem+json";
                return new ValueTask(context.HttpContext.Response.WriteAsJsonAsync(new
                {
                    type = Problems.TypePrefix + "rate_limited",
                    title = "Too Many Requests",
                    status = StatusCodes.Status429TooManyRequests,
                    code = "rate_limited",
                    detail = "Too many sign-ups from here. Try again in an hour.",
                }, ct));
            };
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // Behind the proxy, ASPNETCORE_FORWARDEDHEADERS_ENABLED makes this the client's address.
            limiter.AddPolicy(WaitlistRateLimit, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = options.WaitlistRequestsPerHour,
                    Window = TimeSpan.FromHours(1),
                    QueueLimit = 0,
                }));
        });

        return builder;
    }
}

/// <summary>Hourly: deletes waitlist entries past their retention (task 040, privacy policy).</summary>
public sealed partial class BetaRetentionJob(
    IServiceScopeFactory scopes, TimeProvider clock, ILogger<BetaRetentionJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // First run after an hour: at startup the database may still be migrating.
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>()
                    .CreateDbContextAsync(stoppingToken);
                var deleted = await BetaService.PurgeAsync(db, clock.GetUtcNow(), stoppingToken);
                if (deleted > 0)
                {
                    LogPurged(logger, deleted);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogFailed(logger, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} waitlist entries past their retention")]
    private static partial void LogPurged(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Waitlist retention run failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
