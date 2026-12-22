namespace Kupro.Api.Features.Feedback;

/// <summary>The feedback widget's intake and keys (task 047): services, options and the intake's CORS rule.</summary>
public static class FeedbackSetup
{
    /// <summary>
    /// CORS policy for the intake: any site may ask, since the allowed sites are per key and a preflight carries no
    /// key. The intake itself refuses a report from a site its key doesn't allow, so this opens nothing more.
    /// </summary>
    public const string Cors = "feedback";

    public static IHostApplicationBuilder AddKuproFeedback(this IHostApplicationBuilder builder)
    {
        builder.Services.Configure<FeedbackOptions>(builder.Configuration.GetSection(FeedbackOptions.Section));
        builder.Services.AddScoped<FeedbackKeyService>();
        builder.Services.AddScoped<FeedbackIntakeService>();
        builder.Services.AddScoped<OwnFeedbackService>();
        builder.Services.AddScoped<FeedbackUpdates>();
        builder.Services.AddScoped<FeedbackNotifications>();
        builder.Services.AddScoped<IFeedbackNotifySender, FeedbackEmailSender>();
        builder.Services.AddHostedService<FeedbackNotifyJob>();
        builder.Services.AddSingleton<FeedbackMail>();
        builder.Services.AddSingleton<FeedbackAddressLimiter>();
        builder.Services.AddCors(cors => cors.AddPolicy(Cors, policy => policy
            .SetIsOriginAllowed(_ => true)
            .WithMethods(HttpMethods.Get, HttpMethods.Post)
            .WithHeaders("Content-Type", FeedbackIntakeService.KeyHeader)
            .SetPreflightMaxAge(TimeSpan.FromHours(1))));
        return builder;
    }
}
