// Single source of truth for the service topology (ADR-012).
// `aspire run` → local dev stack; `aspire publish` → deploy/docker-compose.yaml.
var builder = DistributedApplication.CreateBuilder(args);

builder.AddDockerComposeEnvironment("compose")
    // Production telemetry goes to the self-hosted Grafana stack (ADR-014), not to an Aspire dashboard container.
    .WithDashboard(false)
    .WithRepoRelativeBindMounts()
    .WithBackupNetworkAndVolumes()
    // Come back after a VPS reboot or crash; `migrations` is one-shot and must stay exited.
    .ConfigureComposeFile(file =>
    {
        foreach (var service in file.Services.Where(s => s.Key != "migrations").Select(s => s.Value))
        {
            service.Restart = "unless-stopped";
        }
    });

var (otelCollector, grafana) = builder.AddObservability();

// Our image (infrastructure/postgres) on the A/B data volumes, with the backup agent next to it (ADR-016).
var postgres = builder.AddPostgres("postgres")
    .WithBackupVolumes()
    .WithLifetime(ContainerLifetime.Persistent);

var database = postgres.AddDatabase("kupro");

// Fixed host port so dev tokens keep a stable issuer; 8180 avoids the common 8080 clash.
// Image = Keycloak + the kupro theme + the realm (infrastructure/keycloak); the realm reads REALM_* at first import.
var keycloak = builder.AddKeycloak("keycloak", port: 8180)
    .WithDockerfile("../..", "infrastructure/keycloak/Dockerfile")
    .WithDataVolume("kupro-keycloak-data")
    // MCP authorization needs these preview features (ADR-005 IMP-001).
    .WithEnvironment("KC_FEATURES", "resource-indicators,cimd")
    .WithLifetime(ContainerLifetime.Persistent);

otelCollector.WithScrapeTargets(postgres, keycloak);

var backupAgent = builder.AddBackupAgent(otelCollector);

// Same API image in `migrate` mode: applies EF migrations, then exits (ADR-012 IMP-003).
// No launch profile, so it does not claim the API's port.
const string ApiProject = "../Kupro.Api/Kupro.Api.csproj";
var migrations = builder.AddDotnetProject("migrations", ApiProject, options => options.ExcludeLaunchProfile = true)
    .WithArgs("migrate")
    .WithReference(database)
    .WaitFor(database)
    .WithTelemetryTo(otelCollector);

var api = builder.AddDotnetProject("api", ApiProject)
    .WithReference(database)
    .WaitForCompletion(migrations)
    .WithReference(keycloak)
    .WaitFor(keycloak)
    .WithHttpHealthCheck("/health")
    .WithExternalHttpEndpoints()
    .WithTelemetryTo(otelCollector);

// Meeting agent AI (task 015). Locally opt-in, else the API falls back to its keyword extractor and hides the mic:
// `dotnet user-secrets set Parameters:scaleway-ai-key <key>` in this project.
if (builder.ExecutionContext.IsPublishMode || !string.IsNullOrEmpty(builder.Configuration["Parameters:scaleway-ai-key"]))
{
    api.WithMeetingAgent();
}

if (builder.ExecutionContext.IsPublishMode)
{
    // Public URL users' browsers reach Keycloak on (e.g. https://auth.kupro.dk); also baked into the SPA.
    var keycloakPublicUrl = builder.AddParameter("keycloak-public-url");
    api.WithEnvironment("Auth__PublicAuthority", ReferenceExpression.Create($"{keycloakPublicUrl}/realms/kupro"));

    // Keycloak runs in production mode (`start`) behind the reverse proxy, which terminates TLS.
    keycloak
        .WithEnvironment("KC_HOSTNAME", keycloakPublicUrl)
        .WithEnvironment("KC_HTTP_ENABLED", "true")
        .WithEnvironment("KC_PROXY_HEADERS", "xforwarded")
        // Tokens carry the public issuer, but the API fetches keys over the internal network.
        .WithEnvironment("KC_HOSTNAME_BACKCHANNEL_DYNAMIC", "true");

    // Keycloak's data in the shared Postgres cluster instead of its embedded H2 file, so one backup covers both.
    // infrastructure/postgres/init (in the image) creates its role and database when the cluster is first created.
    var keycloakDbPassword = builder.AddParameter("keycloak-db-password", secret: true);
    postgres.WithEnvironment("KEYCLOAK_DB_PASSWORD", keycloakDbPassword);
    keycloak
        .WithEnvironment("KC_DB", "postgres")
        .WithEnvironment("KC_DB_URL", ReferenceExpression.Create(
            $"jdbc:postgresql://{postgres.Resource.PrimaryEndpoint.Property(EndpointProperty.HostAndPort)}/keycloak"))
        .WithEnvironment("KC_DB_USERNAME", "keycloak")
        .WithEnvironment("KC_DB_PASSWORD", keycloakDbPassword)
        .WaitFor(postgres);

    // The app's public URL, on the app. subdomain (ADR-017), e.g. https://app.kupro.dk. Also the MCP resource URL =
    // token audience for MCP clients using resource indicators (ADR-005 IMP-001).
    var apiPublicUrl = builder.AddParameter("api-public-url");
    api.WithEnvironment("Api__PublicUrl", apiPublicUrl);

    // Realm import: the web client's URLs and Keycloak's email. Applied on first import only.
    var smtp = builder.AddSmtpCredentials();
    keycloak
        .WithEnvironment("REALM_APP_URL", apiPublicUrl)
        .WithEnvironment("REALM_SMTP_HOST", Smtp.Host)
        .WithEnvironment("REALM_SMTP_PORT", Smtp.Port)
        .WithEnvironment("REALM_SMTP_STARTTLS", "true")
        .WithEnvironment("REALM_SMTP_AUTH", "true")
        .WithEnvironment("REALM_SMTP_USER", smtp.User)
        .WithEnvironment("REALM_SMTP_PASSWORD", smtp.Password)
        .WithEnvironment("REALM_SMTP_FROM", builder.AddParameter("keycloak-smtp-from"));

    // The app's own emails (waitlist, invites, exports, warnings) through the same TEM relay and credentials.
    api.WithEnvironment("Email__Host", Smtp.Host)
        .WithEnvironment("Email__Port", Smtp.Port)
        .WithEnvironment("Email__User", smtp.User)
        .WithEnvironment("Email__Password", smtp.Password)
        .WithEnvironment("Email__From", builder.AddParameter("email-from"))
        .WithEnvironment("Email__ReplyTo", builder.AddParameter("email-reply-to"));

    // Attachments in OVHcloud Object Storage (ADR-004). Bucket and CORS rule are set up once by hand (deploy runbook).
    var storageUrl = builder.AddParameter("storage-url");
    var storageRegion = builder.AddParameter("storage-region");
    api.WithEnvironment("Storage__ServiceUrl", storageUrl)
        .WithEnvironment("Storage__Region", storageRegion)
        .WithEnvironment("Storage__Bucket", builder.AddParameter("storage-bucket"))
        .WithEnvironment("Storage__AccessKey", builder.AddParameter("storage-access-key"))
        .WithEnvironment("Storage__SecretKey", builder.AddParameter("storage-secret-key", secret: true));

    // Data Protection keys (ADR-019): same endpoint, own bucket and S3 user, also created by hand.
    api.WithEnvironment("KeyStorage__ServiceUrl", storageUrl)
        .WithEnvironment("KeyStorage__Region", storageRegion)
        .WithEnvironment("KeyStorage__Bucket", builder.AddParameter("keys-bucket"))
        .WithEnvironment("KeyStorage__AccessKey", builder.AddParameter("keys-access-key"))
        .WithEnvironment("KeyStorage__SecretKey", builder.AddParameter("keys-secret-key", secret: true));

    // Free guests per seat (ADR-013): 5 on hosted Kupro. Empty means no cap, as for self-hosting.
    api.WithEnvironment("Members__GuestsPerSeat", builder.AddParameter("members-guests-per-seat"));

    // Private beta (task 040, ADR-013): agents per seat (1 on hosted Kupro; empty: no cap), and whether creating a
    // workspace needs a beta invite (true on hosted Kupro; empty or false: anyone can). The site's URL is the one origin
    // allowed to post the waitlist form, and where waitlist emails link. Requests for more AI hours (task 043) email the
    // operator address; empty: only a log line.
    var sitePublicUrl = builder.AddParameter("site-public-url");
    api.WithEnvironment("Members__AgentsPerSeat", builder.AddParameter("members-agents-per-seat"))
        .WithEnvironment("Beta__InviteOnly", builder.AddParameter("beta-invite-only"))
        .WithEnvironment("Beta__SiteUrl", sitePublicUrl)
        .WithEnvironment("Beta__OperatorEmail", builder.AddParameter("beta-operator-email"));

    // Voice reports (task 059): whether people may send Kupro the recording of a voice command that went wrong. On unless
    // false.
    api.WithEnvironment("VoiceReports__Enabled", builder.AddParameter("voice-reports-enabled"));

    // Kupro's own feedback button (task 047 §5): the key of the operator's own site in Settings → Feedback. Empty: no
    // button.
    api.WithEnvironment("Feedback__Key", builder.AddParameter("feedback-key"));

    // Kupro's Trello API key (ADR-019 Source access): Trello pairs it with each user's token. Empty: Trello imports
    // only through a snapshot upload.
    api.WithEnvironment("Imports__TrelloKey", builder.AddParameter("trello-api-key"));

    // Docker probes /alive every 10 s. Besides restart/health status, Grafana's "API down" alert counts these
    // requests (ADR-014), so without a healthcheck the API would look down. The runtime image has bash, no curl.
    // No `ports:`: Traefik reaches services over the Docker network, so a published host port would only bypass it.
    api.PublishAsDockerComposeService((_, service) =>
    {
        service.Ports.Clear();
        service.Healthcheck = new()
        {
            Test =
            [
                "CMD", "bash", "-c",
                "exec 3<>/dev/tcp/localhost/$${HTTP_PORTS} && printf 'GET /alive HTTP/1.0\\r\\nHost: localhost\\r\\n\\r\\n' >&3 && head -1 <&3 | grep -q ' 200 '",
            ],
            Interval = "10s",
            Timeout = "5s",
            Retries = 6,
            StartPeriod = "30s",
        };
    });

    // Prod SPA = web/Dockerfile (bun build → nginx), build context = repo root (ADR-012 IMP-002).
    builder.AddDockerfile("web", "../..", "web/Dockerfile")
        .WithBuildArg("VITE_KEYCLOAK_URL", keycloakPublicUrl)
        .WithEnvironment("API_UPSTREAM", api.GetEndpoint("http"))
        .WithHttpEndpoint(targetPort: 80)
        .WithExternalHttpEndpoints()
        .PublishAsDockerComposeService((_, service) => service.Ports.Clear())
        .WaitFor(api);

    // Public website (ADR-017): static Astro build in nginx, on the apex domain (e.g. https://kupro.dk).
    builder.AddDockerfile("site", "../..", "site/Dockerfile")
        .WithBuildArg("SITE_URL", sitePublicUrl)
        .WithBuildArg("PUBLIC_APP_URL", apiPublicUrl)
        .WithHttpEndpoint(targetPort: 80)
        .WithExternalHttpEndpoints()
        .PublishAsDockerComposeService((_, service) => service.Ports.Clear());
}
else
{
    // Advertised to clients (CLI device login) via GET /api/v1/status.
    api.WithEnvironment("Auth__PublicAuthority",
        ReferenceExpression.Create($"{keycloak.GetEndpoint("http")}/realms/kupro"));
    // MCP resource URL = token audience for MCP clients using resource indicators (ADR-005 IMP-001).
    api.WithEnvironment("Api__PublicUrl", api.GetEndpoint("http"));

    // Keycloak's emails land in Mailpit (UI on :8125; 8025 is often taken). Persistent like Keycloak, so both share a network.
    var mailpit = builder.AddContainer("mailpit", "axllent/mailpit", "v1.31.5")
        .WithHttpEndpoint(port: 8125, targetPort: 8025)
        .WithEndpoint(targetPort: 1025, name: "smtp")
        .WithLifetime(ContainerLifetime.Persistent);
    grafana.WithAlertMailTo(mailpit);
    // The app's emails land there too: waitlist confirmations and invites are links to click (task 040).
    var mailpitSmtp = mailpit.GetEndpoint("smtp");
    api.WithEnvironment("Email__Host", mailpitSmtp.Property(EndpointProperty.Host))
        .WithEnvironment("Email__Port", mailpitSmtp.Property(EndpointProperty.Port))
        .WithEnvironment("Email__StartTls", "false")
        .WithEnvironment("Email__From", "Kupro <no-reply@kupro.local>");
    keycloak
        // Realm plus dev users (kupro-users-0.json); the image has the realm only.
        .WithRealmImport("./Realms")
        .WithEnvironment("REALM_APP_URL", "http://localhost:5180")
        .WithEnvironment("REALM_SMTP_HOST", "mailpit")
        .WithEnvironment("REALM_SMTP_PORT", "1025")
        .WithEnvironment("REALM_SMTP_STARTTLS", "false")
        .WithEnvironment("REALM_SMTP_AUTH", "false")
        .WithEnvironment("REALM_SMTP_USER", "")
        .WithEnvironment("REALM_SMTP_PASSWORD", "")
        .WithEnvironment("REALM_SMTP_FROM", "no-reply@kupro.local");

    // Attachments (task 008): Silo (maintained MinIO fork) as the local S3 endpoint; production uses OVHcloud Object Storage (ADR-004).
    // Fixed port and CORS for the SPA origin: browsers upload straight to it with presigned URLs.
    var storageSecret = ParameterResourceBuilderExtensions.CreateDefaultPasswordParameter(builder, "storage-secret", special: false);
    var storage = builder.AddContainer("storage", "pgsty/silo", "RELEASE.2026-09-16T00-00-00Z")
        .WithArgs("server", "/data")
        .WithVolume("kupro-storage-data", "/data")
        .WithEnvironment("MINIO_ROOT_USER", "kupro")
        .WithEnvironment("MINIO_ROOT_PASSWORD", ReferenceExpression.Create($"{storageSecret}"))
        .WithEnvironment("MINIO_API_CORS_ALLOW_ORIGIN", "http://localhost:5180")
        .WithHttpEndpoint(port: 8190, targetPort: 9000)
        .WithHttpHealthCheck("/minio/health/live");
    api.WithEnvironment("Storage__ServiceUrl", storage.GetEndpoint("http"))
        .WithEnvironment("Storage__AccessKey", "kupro")
        .WithEnvironment("Storage__SecretKey", ReferenceExpression.Create($"{storageSecret}"))
        .WithEnvironment("Storage__CreateBucket", "true")
        .WithEnvironment("KeyStorage__ServiceUrl", storage.GetEndpoint("http"))
        .WithEnvironment("KeyStorage__Bucket", "kupro-keys")
        .WithEnvironment("KeyStorage__AccessKey", "kupro")
        .WithEnvironment("KeyStorage__SecretKey", ReferenceExpression.Create($"{storageSecret}"))
        .WithEnvironment("KeyStorage__CreateBucket", "true")
        .WaitFor(storage);
    backupAgent.WithLocalBuckets(storage, "kupro", storageSecret);

    builder.AddViteApp("web", "../../web")
        .WithBun()
        // Fixed port: the dev realm allows exactly this origin and redirect URI.
        .WithEndpoint("http", endpoint => endpoint.Port = 5180)
        .WithEnvironment("VITE_KEYCLOAK_URL", keycloak.GetEndpoint("http"))
        .WithReference(api)
        .WaitFor(api);

    // Public website (ADR-017): Astro dev server; its sign-in and beta links point at the local SPA.
    // astro.config.mjs reads PORT.
    var site = builder.AddJavaScriptApp("site", "../../site", "dev")
        .WithBun()
        .WithHttpEndpoint(env: "PORT")
        .WithEnvironment("PUBLIC_APP_URL", "http://localhost:5180");
    // The waitlist form posts from the site (task 040); locally, workspaces stay open to everyone (no Beta:InviteOnly).
    api.WithEnvironment("Beta__SiteUrl", site.GetEndpoint("http"));
}

builder.Build().Run();
