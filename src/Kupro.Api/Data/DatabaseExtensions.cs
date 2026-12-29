using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Kupro.Api.Data;

public static class DatabaseExtensions
{
    /// <summary>Connection string name; matches the Aspire database resource in the AppHost.</summary>
    public const string ConnectionName = "kupro";

    /// <summary>Command-line argument that runs migrations and exits instead of serving HTTP (ADR-012 IMP-003).</summary>
    public const string MigrateCommand = "migrate";

    /// <summary>
    /// The backup agent reads the migration history for "restore to just before migration X" (ADR-016). Its role only
    /// exists in our Postgres image, not in test containers. Re-run on every migrate, so a database loaded with
    /// pg_restore gets the grant too.
    /// </summary>
    private const string GrantBackupAgentSql = """
        DO $$
        BEGIN
            IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'backup_agent') THEN
                GRANT SELECT ON "__EFMigrationsHistory" TO backup_agent;
            END IF;
        END $$;
        """;

    public static IHostApplicationBuilder AddKuproDatabase(this IHostApplicationBuilder builder)
    {
        // Scoped (not pooled) factory: contexts take the request's WorkspaceContext for the tenant filter.
        builder.Services.AddScoped<WorkspaceContext>();

        // Production only logs these query warnings; dev and tests fail on them, so no new query adds one unseen.
        var strict = !builder.Environment.IsProduction();
        builder.Services.AddDbContextFactory<KuproDbContext>(
            options => options
                .UseNpgsql(WithSearchSettings(builder.Configuration.GetConnectionString(ConnectionName)))
                .UseSnakeCaseNamingConvention()
                .ConfigureWarnings(w =>
                {
                    // False alarm: an NpgsqlTsVector (Issue.SearchVector) is enumerable, but a scalar to Postgres.
                    w.Ignore(CoreEventId.AccidentalScalarCollection);
                    if (strict)
                    {
                        w.Throw(CoreEventId.RowLimitingOperationWithoutOrderByWarning,
                            RelationalEventId.MultipleCollectionIncludeWarning);
                    }
                }),
            ServiceLifetime.Scoped);

        // Adds the Npgsql health check, retries and OpenTelemetry on top of our own registration.
        builder.EnrichNpgsqlDbContext<KuproDbContext>();

        return builder;
    }

    /// <summary>
    /// pg_trgm's <c>&lt;%</c> reads its threshold from a setting, and its default (0.6) misses one-letter typos in short
    /// words. Set per connection, so it costs no round trip and a restored database keeps it.
    /// </summary>
    private static string? WithSearchSettings(string? connectionString)
    {
        if (connectionString is null)
        {
            return null;
        }

        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        settings.Options = $"{settings.Options} -c pg_trgm.word_similarity_threshold=0.5".Trim();
        return settings.ConnectionString;
    }

    /// <summary>
    /// Applies pending EF migrations, creating the database if needed. Waits while Postgres is still starting, because
    /// compose only orders container start, not readiness.
    /// </summary>
    public static async Task MigrateDatabaseAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DatabaseExtensions));
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<KuproDbContext>>();

        await using var db = await factory.CreateDbContextAsync(ct);
        await WaitForServerAsync(db.Database.GetConnectionString(), logger, ct);
        await db.Database.MigrateAsync(ct);
        await db.Database.ExecuteSqlRawAsync(GrantBackupAgentSql, ct);
        logger.LogInformation("Database migrated");
    }

    /// <summary>
    /// Probes with a bare connection: through EF, every refused attempt would log an Error and trip the errors alert on a
    /// normal deploy.
    /// </summary>
    private static async Task WaitForServerAsync(string? connectionString, ILogger logger, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync(ct);
                return;
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InvalidCatalogName)
            {
                return; // The server is up; MigrateAsync creates the database.
            }
            catch (NpgsqlException ex) when (attempt < 30 && ex.IsTransient)
            {
                logger.LogWarning("Database not ready (attempt {Attempt}): {Message}", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
    }
}
