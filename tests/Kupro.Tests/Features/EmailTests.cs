using System.Net;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Kupro.Api.Features.Beta;
using Kupro.Api.Features.Email;
using Kupro.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Kupro.Tests.Features;

/// <summary>Mailpit, the SMTP catcher dev and E2E use in place of Scaleway TEM; one container per test class.</summary>
public sealed class MailpitFixture : IAsyncLifetime
{
    private const int Smtp = 1025;
    private const int Http = 8025;

    private readonly IContainer _container = new ContainerBuilder("axllent/mailpit:v1.31.5")
        .WithPortBinding(Smtp, true)
        .WithPortBinding(Http, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(Http).ForPath("/livez")))
        .Build();

    public IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        ["Email:Host"] = _container.Hostname,
        ["Email:Port"] = _container.GetMappedPublicPort(Smtp).ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["Email:StartTls"] = "false",
        ["Email:From"] = "Kupro <no-reply@kupro.test>",
        ["Email:ReplyTo"] = "contact@kupro.test",
        ["Beta:SiteUrl"] = "https://site.test",
        ["Beta:WaitlistRequestsPerHour"] = "1000",
    };

    public HttpClient Api() => new() { BaseAddress = new Uri($"http://{_container.Hostname}:{_container.GetMappedPublicPort(Http)}") };

    /// <summary>The newest message to <paramref name="to"/>, waiting up to 10 s for it.</summary>
    public async Task<JsonElement> LatestToAsync(string to, CancellationToken ct)
    {
        using var api = Api();
        for (var i = 0; i < 50; i++)
        {
            using var search = JsonDocument.Parse(await api.GetStringAsync($"/api/v1/search?query={Uri.EscapeDataString($"to:\"{to}\"")}", ct));
            var messages = search.RootElement.GetProperty("messages");
            if (messages.GetArrayLength() > 0)
            {
                var id = messages[0].GetProperty("ID").GetString();
                return JsonElement.Parse(await api.GetStringAsync($"/api/v1/message/{id}", ct));
            }

            await Task.Delay(200, ct);
        }

        throw new TimeoutException($"No email to {to} in Mailpit");
    }

    public ValueTask InitializeAsync() => new(_container.StartAsync());

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}

/// <summary>Outgoing email over SMTP (Scaleway TEM in production, ADR-006), against Mailpit.</summary>
public sealed class EmailTests(PostgresFixture postgres, MailpitFixture mailpit)
    : ApiTestBase(postgres, mailpit.Settings), IClassFixture<MailpitFixture>
{
    private readonly PostgresFixture _postgres = postgres;

    [Fact]
    public async Task With_a_host_the_api_sends_over_smtp_from_no_reply_with_danish_letters()
    {
        Factory.Services.GetRequiredService<IEmailSender>().ShouldBeOfType<SmtpEmailSender>();
        var to = $"{Guid.NewGuid():N}@mail.test";

        await Factory.Services.GetRequiredService<IEmailSender>().SendAsync(
            new EmailMessage(to, "Bekræft din plads", "Hej\n\nÆble, øl og å."), Ct);

        var message = await mailpit.LatestToAsync(to, Ct);
        message.GetProperty("Subject").GetString().ShouldBe("Bekræft din plads");
        message.GetProperty("From").GetProperty("Address").GetString().ShouldBe("no-reply@kupro.test");
        message.GetProperty("From").GetProperty("Name").GetString().ShouldBe("Kupro");
        message.GetProperty("ReplyTo").GetArrayLength().ShouldBe(0);
        message.GetProperty("Text").GetString()!.ShouldContain("Æble, øl og å.");
    }

    [Fact]
    public async Task A_waitlist_sign_up_emails_a_confirmation_link_that_works()
    {
        var to = $"{Guid.NewGuid():N}@mail.test";
        var client = Factory.CreateClient();

        (await client.PostAsJsonAsync("/api/v1/waitlist", new JoinWaitlistRequest(to, "da", true, "Samtykke"), Json.Options, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);

        var message = await mailpit.LatestToAsync(to, Ct);
        message.GetProperty("Subject").GetString().ShouldBe("Bekræft din plads i Kupros lukkede beta");
        var text = message.GetProperty("Text").GetString()!;
        text.ShouldContain("https://site.test/da/beta?confirm=");
        // Signed by a person, so it comes from the mailbox they read.
        message.GetProperty("From").GetProperty("Address").GetString().ShouldBe("contact@kupro.test");
        message.GetProperty("From").GetProperty("Name").GetString().ShouldBe("Kupro");
        var html = WebUtility.HtmlDecode(message.GetProperty("HTML").GetString()!);
        html.ShouldContain(">Bekræft, at det var dig</a>");
        html.ShouldContain(">Fjern mig fra listen</a>");
        html.ShouldNotContain(">https://");
        var token = Uri.UnescapeDataString(System.Text.RegularExpressions.Regex.Match(text, @"[?&]confirm=([^\s&]+)").Groups[1].Value);
        await ReadAsync<WaitlistConfirmed>(await client.PostAsJsonAsync("/api/v1/waitlist/confirm", new WaitlistLinkRequest(token), Json.Options, Ct));
    }

    [Fact]
    public async Task A_mailbox_on_another_domain_is_only_the_reply_to()
    {
        await using var app = Factory.WithWebHostBuilder(b => b.UseSetting("Email:ReplyTo", "team@elsewhere.test"));
        var to = $"{Guid.NewGuid():N}@mail.test";

        await app.Services.GetRequiredService<IEmailSender>().SendAsync(new EmailMessage(to, "Hi", "Hi", FromMailbox: true), Ct);

        var message = await mailpit.LatestToAsync(to, Ct);
        message.GetProperty("From").GetProperty("Address").GetString().ShouldBe("no-reply@kupro.test");
        message.GetProperty("ReplyTo")[0].GetProperty("Address").GetString().ShouldBe("team@elsewhere.test");
    }

    [Fact]
    public void Without_a_host_emails_are_only_logged()
    {
        using var factory = new KuproApiFactory(_postgres);
        factory.Services.GetRequiredService<IEmailSender>().ShouldBeOfType<LoggingEmailSender>();
    }
}
