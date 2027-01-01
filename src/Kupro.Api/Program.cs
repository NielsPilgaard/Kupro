using System.Text.Json;
using System.Text.Json.Serialization;
using Kupro.Api.Auth;
using Kupro.Api.Common;
using Kupro.Api.Data;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Ai;
using Kupro.Api.Features.Attachments;
using Kupro.Api.Features.Beta;
using Kupro.Api.Features.Comments;
using Kupro.Api.Features.Decisions;
using Kupro.Api.Features.Feedback;
using Kupro.Api.Features.Email;
using Kupro.Api.Features.Exports;
using Kupro.Api.Features.Imports;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Outbox;
using Kupro.Api.Features.Plan;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Realtime;
using Kupro.Api.Features.Sprints;
using Kupro.Api.Features.Time;
using Kupro.Api.Features.Voice;
using Kupro.Api.Features.Voice.Reports;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Mcp;
using Kupro.Api.Tenancy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Polly;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddKuproDatabase();
builder.AddKuproAuth();
builder.AddKuproMcp();
builder.AddKuproBeta();
builder.AddKuproFeedback();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddWorkspaceCache();
builder.AddKuproOutbox();
builder.AddKuproEmail();
builder.Services.Configure<MembersOptions>(builder.Configuration.GetSection(MembersOptions.Section));
builder.Services.AddScoped<WorkspaceService>();
builder.Services.AddScoped<ProjectService>();
builder.Services.AddScoped<LabelService>();
builder.Services.AddScoped<ActivityLog>();
builder.Services.AddScoped<SprintLedger>();
builder.Services.AddScoped<IssueService>();
builder.Services.AddScoped<SprintService>();
builder.Services.AddScoped<PlanService>();
builder.Services.AddScoped<CommentService>();
builder.Services.AddScoped<DecisionService>();
builder.Services.AddScoped<ReviewService>();
builder.Services.AddScoped<ActivityFeed>();
builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection(StorageOptions.Section));
builder.Services.AddSingleton<ObjectStorage>();
builder.Services.AddScoped<AttachmentService>();
builder.Services.AddScoped<ExportService>();
builder.Services.AddSingleton<ExportSignal>();
builder.Services.AddHostedService<ExportJob>();
// Keys sit in their own bucket, so a database dump alone can't decrypt the source tokens in it (ADR-019).
builder.Services.AddKeyedSingleton(ImportTokens.KeyStorage, (services, _) => new ObjectStorage(Options.Create(
    services.GetRequiredService<IConfiguration>().GetSection(ImportTokens.KeyStorage).Get<StorageOptions>() ?? new())));
builder.Services.AddDataProtection().SetApplicationName("Kupro");
builder.Services.AddOptions<KeyManagementOptions>().Configure<IServiceProvider>((options, services) =>
{
    var keys = services.GetRequiredKeyedService<ObjectStorage>(ImportTokens.KeyStorage);
    if (keys.Enabled)
    {
        options.XmlRepository = new S3KeyRepository(keys);
    }
});
builder.Services.AddSingleton<ImportTokens>();
builder.Services.Configure<ImportOptions>(builder.Configuration.GetSection(ImportOptions.Section));
builder.Services.AddSingleton<ImportSnapshots>();
builder.Services.AddHttpClient(nameof(ImportSources)).ConfigurePrimaryHttpMessageHandler(services =>
    services.GetRequiredService<Microsoft.Extensions.Options.IOptions<ImportOptions>>().Value.AllowPrivateAddresses
        ? new SocketsHttpHandler()
        : new SocketsHttpHandler { ConnectCallback = PublicAddresses.ConnectAsync });
builder.Services.AddSingleton<ImportSources>();
builder.Services.AddSingleton<ImportMetrics>();
builder.Services.AddSingleton<ImportSignal>();
builder.Services.AddScoped<ImportService>();
builder.Services.AddRateLimiter(limiter => limiter.AddPolicy<Guid, ImportUploadPolicy>(ImportUploadPolicy.Name));
builder.Services.AddScoped<ImportCommit>();
builder.Services.AddHostedService<ImportJob>();
builder.Services.AddScoped<RealtimeEvents>();
builder.Services.AddSingleton<WorkspaceConnections>();
builder.Services.AddScoped<HeardChanges>();
builder.Services.AddScoped<MeetingService>();
builder.Services.AddScoped<MeetingBudget>();
builder.Services.AddSingleton<MeetingAgentMetrics>();
builder.Services.AddHostedService<MeetingRetentionJob>();
builder.Services.AddScoped<TimeService>();
builder.Services.AddHostedService<TimeRetentionJob>();
// Meeting agent vendors (ADR-015): OpenAI-compatible endpoints routed per language. AiRouter picks the workspace's own
// connection or Kupro's configured route (ADR-022); with neither, the offline keyword extractor proposes clear commands.
builder.Services.Configure<MeetingAgentOptions>(builder.Configuration.GetSection(MeetingAgentOptions.Section));
builder.Services.Configure<AiOptions>(builder.Configuration.GetSection(AiOptions.Section));
builder.Services.Configure<VoiceOptions>(builder.Configuration.GetSection(VoiceOptions.Section));
// Model calls are interactive and billed: one short attempt, then the caller falls back (ADR-015 IMP-007). The standard
// handler's retries would bill a POST twice and triple the wait, and its circuit breaker is per client, so one
// workspace's broken endpoint would trip it for every workspace. RemoveAllResilienceHandlers is the documented opt-out
// from ConfigureHttpClientDefaults, still marked experimental.
#pragma warning disable EXTEXP0001
builder.Services.AddHttpClient(AiHttp.Server).RemoveAllResilienceHandlers()
    .AddResilienceHandler(AiHttp.Server, pipeline => pipeline.AddTimeout(AiHttp.Timeout));
// A workspace's own endpoint is whatever its owner typed: public addresses only, no redirects (ADR-022 decision 6).
builder.Services.AddHttpClient(AiHttp.Workspace).ConfigurePrimaryHttpMessageHandler(services =>
    services.GetRequiredService<Microsoft.Extensions.Options.IOptions<AiOptions>>().Value.AllowPrivateAddresses
        ? new SocketsHttpHandler { AllowAutoRedirect = false }
        : new SocketsHttpHandler { AllowAutoRedirect = false, ConnectCallback = PublicAddresses.ConnectAsync })
    .RemoveAllResilienceHandlers()
    .AddResilienceHandler(AiHttp.Workspace, pipeline => pipeline.AddTimeout(AiHttp.Timeout));
#pragma warning restore EXTEXP0001
builder.Services.AddSingleton<ISpeechToText, OpenAiSpeechToText>();
builder.Services.AddSingleton<IProposalExtractor, OpenAiProposalExtractor>();
builder.Services.AddSingleton<IAiModels, OpenAiModels>();
builder.Services.AddSingleton<AiKeys>();
builder.Services.AddScoped<AiRouter>();
builder.Services.AddScoped<AiConnectionService>();
builder.Services.AddScoped<AiCalls>();
// Voice control (task 036): the voice-commands capability, or keyword matching when nothing serves it.
builder.Services.AddSingleton<IVoiceInterpreter, OpenAiVoiceInterpreter>();
builder.Services.AddSingleton<VoiceMetrics>();
builder.Services.AddScoped<VoiceService>();
builder.Services.Configure<VoiceReportOptions>(builder.Configuration.GetSection(VoiceReportOptions.Section));
builder.Services.AddSingleton<VoiceReportMetrics>();
builder.Services.AddScoped<VoiceReportService>();
builder.Services.AddHostedService<VoiceReportRetentionJob>();
builder.Services.AddSignalR().AddJsonProtocol(options =>
    options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
builder.Services
    .AddControllers(options =>
    {
        options.Filters.Add(new ProducesAttribute("application/json"));
        options.Filters.Add<WorkspaceAccessFilter>();
    })
    .AddJsonOptions(options => ConfigureJson(options.JsonSerializerOptions))
    .ConfigureApiBehaviorOptions(options => options.InvalidModelStateResponseFactory = Problems.ValidationProblem);
// OpenAPI generation reads the minimal-API JSON options, so both must agree.
builder.Services.ConfigureHttpJsonOptions(options => ConfigureJson(options.SerializerOptions));
builder.Services.AddProblemDetails();
builder.Services.AddKuproRequestLogging();
builder.Services.AddKuproOpenApi();

var app = builder.Build();

if (args.Contains(DatabaseExtensions.MigrateCommand))
{
    try
    {
        await app.Services.MigrateDatabaseAsync();
    }
    catch (Exception ex)
    {
        app.Logger.LogCritical(ex, "Database migration failed");
        throw;
    }
    finally
    {
        // A one-shot run exits before the exporters' first batch; without this its logs never reach Grafana (ADR-014).
        app.Services.FlushTelemetry();
    }

    return;
}

// Outermost, so the logged status and duration include exception handling.
app.UseHttpLogging();
app.UseExceptionHandler();
app.UseStatusCodePages();

app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseMiddleware<IdempotencyMiddleware>();

app.MapOpenApi().AllowAnonymous();
app.MapControllers();
app.MapKuproMcp();
app.MapHub<WorkspaceHub>(WorkspaceHub.Path);
app.MapDefaultEndpoints();

await app.RunAsync();

static void ConfigureJson(JsonSerializerOptions options)
{
    options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    options.NumberHandling = JsonNumberHandling.Strict;
}

public partial class Program;
