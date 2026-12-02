using System.ComponentModel.DataAnnotations;
using Kupro.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Kupro.Api.Features.Users;

/// <summary>Identity claims from Keycloak used to provision or refresh a <see cref="User"/>.</summary>
/// <param name="EmailTrusted">The token comes from one of our own clients, so its email may replace the stored one.</param>
public sealed record ExternalIdentity(
    string ExternalId, string Email, bool EmailVerified, string DisplayName, string? Locale, bool EmailTrusted);

/// <param name="Id">Kupro user id.</param>
/// <param name="Email">Login email.</param>
/// <param name="DisplayName">Name shown in the UI and activity log.</param>
/// <param name="Locale">UI language: <c>en</c> or <c>da</c>.</param>
/// <param name="TimeZone">IANA time zone id.</param>
/// <param name="Agent">Agent name when the caller is an agent token acting for this user; otherwise null.</param>
/// <param name="VoiceButton">Push-to-talk button style in the web app: <c>topBar</c> (default) or <c>thumb</c>.</param>
/// <param name="VoiceAutoApply">Voice control applies sure changes without asking.</param>
/// <param name="Onboarded">The person answered or skipped the web's first-run question (task 037); false shows it.</param>
public sealed record MeResponse(
    Guid Id, string Email, string DisplayName, string Locale, string TimeZone, string? Agent, VoiceButton VoiceButton, bool VoiceAutoApply,
    bool Onboarded);

/// <param name="DisplayName">New display name.</param>
/// <param name="Locale">UI language: <c>en</c> or <c>da</c>.</param>
/// <param name="TimeZone">IANA time zone id, e.g. <c>Europe/Copenhagen</c>.</param>
/// <param name="VoiceButton">Push-to-talk button style: <c>topBar</c> or <c>thumb</c>.</param>
/// <param name="VoiceAutoApply">Apply sure voice changes without asking. Held ones (unsure, ambiguous, cancelling, new issues) still wait.</param>
/// <param name="Onboarded">True once the first-run question is answered or skipped; false shows it again.</param>
public sealed record UpdateMeRequest(
    [StringLength(200, MinimumLength = 1)] string? DisplayName = null,
    [AllowedValues("en", "da", null)] string? Locale = null,
    [StringLength(64)] string? TimeZone = null,
    VoiceButton? VoiceButton = null,
    bool? VoiceAutoApply = null,
    bool? Onboarded = null);

public sealed class UserService(IDbContextFactory<KuproDbContext> dbFactory, IMemoryCache cache, TimeProvider clock)
{
    public static readonly string[] SupportedLocales = ["en", "da"];
    public const string DefaultTimeZone = "Europe/Copenhagen";

    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Returns the user id for a Keycloak identity, creating the user on first login. Cached so a JWT request costs
    /// no query; on cache miss email and name are refreshed from the token.
    /// </summary>
    public async Task<Guid> EnsureUserAsync(ExternalIdentity identity, CancellationToken ct)
    {
        // A trusted login must reach the upsert even when an untrusted (or unverified) login cached the user first.
        var trust = identity.EmailTrusted ? (identity.EmailVerified ? ":verified" : ":trusted") : "";
        var cacheKey = "user:" + identity.ExternalId + trust;
        if (cache.TryGetValue(cacheKey, out Guid cached))
        {
            return cached;
        }

        // Emails are stored lower-cased so invites match regardless of how the address was typed.
        var emailAddress = identity.Email.ToLowerInvariant();
        var locale = identity.Locale is { } l && SupportedLocales.Contains(l) ? l : "en";
        var newId = Guid.CreateVersion7();
        var now = clock.GetUtcNow();

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // Upsert: concurrent first requests from the same new user must not race into a unique violation.
        // An untrusted email is stored unverified on first login and never replaces the stored one.
        var ids = await db.Database.SqlQuery<Guid>($"""
            INSERT INTO users (id, external_id, email, email_verified, display_name, locale, time_zone, created_at)
            VALUES ({newId}, {identity.ExternalId}, {emailAddress}, {identity.EmailVerified}, {identity.DisplayName},
                    {locale}, {DefaultTimeZone}, {now})
            ON CONFLICT (external_id) DO UPDATE
            SET email = CASE WHEN {identity.EmailTrusted} THEN EXCLUDED.email ELSE users.email END,
                email_verified = CASE WHEN {identity.EmailTrusted} THEN EXCLUDED.email_verified ELSE users.email_verified END,
                display_name = EXCLUDED.display_name
            RETURNING id AS "Value"
            """).ToListAsync(ct);

        var id = ids.Single();
        cache.Set(cacheKey, id, CacheDuration);
        return id;
    }

    public async Task<MeResponse?> GetMeAsync(Guid userId, string? agent, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new MeResponse(u.Id, u.Email, u.DisplayName, u.Locale, u.TimeZone, agent, u.VoiceButton, u.VoiceAutoApply,
                u.OnboardedAt != null))
            .SingleOrDefaultAsync(ct);
    }

    /// <summary>Updates profile fields that are set; returns null for an unknown user or time zone.</summary>
    public async Task<MeResponse?> UpdateMeAsync(Guid userId, string? agent, UpdateMeRequest request, CancellationToken ct)
    {
        if (request.TimeZone is not null && !TimeZoneInfo.TryFindSystemTimeZoneById(request.TimeZone, out _))
        {
            return null;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
        {
            return null;
        }

        user.DisplayName = request.DisplayName ?? user.DisplayName;
        user.Locale = request.Locale ?? user.Locale;
        user.TimeZone = request.TimeZone ?? user.TimeZone;
        user.VoiceButton = request.VoiceButton ?? user.VoiceButton;
        user.VoiceAutoApply = request.VoiceAutoApply ?? user.VoiceAutoApply;
        user.OnboardedAt = request.Onboarded switch
        {
            true => user.OnboardedAt ?? clock.GetUtcNow(),
            false => null,
            null => user.OnboardedAt,
        };
        await db.SaveChangesAsync(ct);

        return new MeResponse(user.Id, user.Email, user.DisplayName, user.Locale, user.TimeZone, agent, user.VoiceButton, user.VoiceAutoApply,
            user.OnboardedAt != null);
    }
}
