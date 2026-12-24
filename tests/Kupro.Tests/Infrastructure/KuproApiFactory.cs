using System.Net.Http.Headers;
using System.Security.Claims;
using Kupro.Api.Auth;
using Kupro.Api.Data;
using Kupro.Api.Features.Feedback;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Kupro.Tests.Infrastructure;

/// <summary>
/// In-process API wired to the shared Testcontainers Postgres. Keycloak is replaced by a local signing key so tests
/// can mint JWTs that go through the real JwtBearer pipeline (including user provisioning).
/// </summary>
/// <param name="settings">Extra configuration, e.g. <see cref="StorageFixture.Settings"/>.</param>
/// <param name="clock">Replaces the system clock, for tests that depend on the date.</param>
public sealed class KuproApiFactory(
    PostgresFixture postgres, IReadOnlyDictionary<string, string?>? settings = null, TimeProvider? clock = null)
    : WebApplicationFactory<Program>
{
    private const string Issuer = "https://keycloak.test/realms/kupro";
    private static readonly SymmetricSecurityKey SigningKey = new("kupro-tests-signing-key-0123456789abcdef"u8.ToArray());

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting($"ConnectionStrings:{DatabaseExtensions.ConnectionName}", postgres.ConnectionString);
        builder.UseSetting("services:keycloak:http:0", "http://keycloak.test");
        // The outbox job off: every test host shares the database, and one host's job would send another test's queued
        // email through its own fake sender. Tests drive the job's pass themselves (ADR-025).
        builder.UseSetting("Outbox:PollSeconds", "0");
        // Only warnings reach the console: every request's Information line made the CI log 55k lines long. Applies to
        // the console provider alone, so tests that capture logs with their own provider still see every level.
        builder.UseSetting("Logging:Console:LogLevel:Default", "Warning");
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
                configuration.SigningKeys.Add(SigningKey);
                options.Configuration = configuration;
                options.ConfigurationManager = null;
                options.TokenValidationParameters.ValidIssuer = Issuer;
                options.TokenValidationParameters.IssuerSigningKey = SigningKey;
            });
            services.ConfigureDbContext<KuproDbContext>(options => options.AddInterceptors(new SprintLedgerGuard()));
            // Off for the same reason as the outbox job: it would claim other tests' reports, on this host's clock.
            services.Remove(services.Single(s => s.ImplementationType == typeof(FeedbackNotifyJob)));
            if (clock is not null)
            {
                services.AddSingleton(clock);
            }
        });
    }

    private static readonly SemaphoreSlim MigrationGate = new(1, 1);
    private static bool _migrated;

    /// <summary>
    /// Starts the server and applies migrations once per test run (test classes run in parallel against one database),
    /// the same way the migrations resource does.
    /// </summary>
    public async Task InitializeDatabaseAsync()
    {
        await MigrationGate.WaitAsync();
        try
        {
            if (!_migrated)
            {
                await Services.MigrateDatabaseAsync();
                _migrated = true;
            }
        }
        finally
        {
            MigrationGate.Release();
        }
    }

    /// <summary>A client authenticated as a Keycloak user (created on first request).</summary>
    /// <param name="clientId">The realm client the token was issued to (<c>azp</c>); not one of ours for a DCR client.</param>
    /// <param name="realmRoles">Keycloak realm roles in the token's <c>realm_access</c>, e.g. <c>kupro-operator</c>.</param>
    public HttpClient CreateUserClient(TestUser user, string clientId = "web", string[]? realmRoles = null) =>
        CreateBearerClient(CreateJwt(user, clientId, realmRoles));

    public HttpClient CreateBearerClient(string bearer)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return client;
    }

    public static string CreateJwt(TestUser user, string clientId = "web", string[]? realmRoles = null) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Claims = realmRoles is null ? null : new Dictionary<string, object>
            {
                ["realm_access"] = new Dictionary<string, object> { ["roles"] = realmRoles },
            },
            Issuer = Issuer,
            Audience = AuthExtensions.Audience,
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(SigningKey, SecurityAlgorithms.HmacSha256),
            Subject = new ClaimsIdentity(
            [
                new Claim("sub", user.Subject),
                new Claim("azp", clientId),
                new Claim("email", user.Email),
                new Claim("email_verified", "true", ClaimValueTypes.Boolean),
                new Claim("name", user.Name),
            ]),
        });
}

/// <summary>A unique Keycloak identity per test, so tests sharing the database don't collide.</summary>
public sealed record TestUser(string Subject, string Email, string Name)
{
    public static TestUser New(string name = "Test User")
    {
        var id = Guid.NewGuid().ToString("N");
        return new TestUser(id, $"{id}@test.kupro", name);
    }
}
