using System.Collections.Concurrent;
using System.Net;
using Kupro.Api.Features.Beta;
using Kupro.Api.Features.Email;
using Kupro.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Kupro.Tests.Features;

/// <summary>The anonymous waitlist form's guards (task 040): rate limit, honeypot, length limits and CORS.</summary>
public sealed class WaitlistAbuseTests(PostgresFixture postgres) : ApiTestBase(postgres, new Dictionary<string, string?>
{
    ["Beta:SiteUrl"] = "https://site.test/",
    ["Beta:WaitlistRequestsPerHour"] = "3",
})
{
    private readonly ConcurrentQueue<EmailMessage> _sent = new();
    private WebApplicationFactory<Program> _app = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _app = Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IEmailSender>(new Outbox(_sent))));
    }

    public override async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await base.DisposeAsync();
    }

    [Fact]
    public async Task One_address_gets_a_few_sign_ups_an_hour_then_429()
    {
        var client = _app.CreateClient();
        for (var i = 0; i < 3; i++)
        {
            (await JoinAsync(client, Request())).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        await ShouldBeProblemAsync(await JoinAsync(client, Request()), HttpStatusCode.TooManyRequests, "rate_limited");
    }

    [Fact]
    public async Task A_filled_honeypot_is_answered_like_any_sign_up_and_dropped()
    {
        var request = Request() with { Website = "https://spam.example" };

        (await JoinAsync(_app.CreateClient(), request)).StatusCode.ShouldBe(HttpStatusCode.Accepted);

        _sent.ShouldNotContain(m => m.To == request.Email);
    }

    [Fact]
    public async Task Consent_and_length_limits_are_checked()
    {
        var client = _app.CreateClient();
        await ShouldBeProblemAsync(await JoinAsync(client, Request() with { Consent = false }), HttpStatusCode.BadRequest, "validation");
        await ShouldBeProblemAsync(await JoinAsync(client, Request() with { SwitchReason = new string('x', 501) }), HttpStatusCode.BadRequest, "validation");
        _sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task Cors_allows_the_site_and_refuses_other_origins()
    {
        var client = _app.CreateClient();

        var site = await PreflightAsync(client, "https://site.test");
        site.Headers.GetValues("Access-Control-Allow-Origin").ShouldBe(["https://site.test"]);

        var other = await PreflightAsync(client, "https://evil.test");
        other.Headers.Contains("Access-Control-Allow-Origin").ShouldBeFalse();

        using var post = new HttpRequestMessage(HttpMethod.Post, "/api/v1/waitlist") { Content = JsonContent.Create(Request(), options: Json.Options) };
        post.Headers.Add("Origin", "https://evil.test");
        (await client.SendAsync(post, Ct)).Headers.Contains("Access-Control-Allow-Origin").ShouldBeFalse();
    }

    private static async Task<HttpResponseMessage> PreflightAsync(HttpClient client, string origin)
    {
        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/v1/waitlist");
        preflight.Headers.Add("Origin", origin);
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "content-type");
        return await client.SendAsync(preflight, Ct);
    }

    private static JoinWaitlistRequest Request() =>
        new($"{Guid.NewGuid():N}@abuse.test", "en", true, "Kupro may keep my email to invite me to the beta.");

    private static Task<HttpResponseMessage> JoinAsync(HttpClient client, JoinWaitlistRequest request) =>
        client.PostAsJsonAsync("/api/v1/waitlist", request, Json.Options, Ct);

    private sealed class Outbox(ConcurrentQueue<EmailMessage> sent) : IEmailSender
    {
        public Task SendAsync(EmailMessage message, CancellationToken ct)
        {
            sent.Enqueue(message);
            return Task.CompletedTask;
        }
    }
}
