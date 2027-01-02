namespace Kupro.Api.Features.Email;

/// <summary>Links to the web app in emails.</summary>
public static class EmailLink
{
    /// <summary>A workspace's page, or null when <c>Api:PublicUrl</c> is unset, as it may be when self-hosted.</summary>
    public static string? Workspace(string? appUrl, string slug) => string.IsNullOrEmpty(appUrl) ? null : $"{appUrl.TrimEnd('/')}/w/{slug}";

    /// <summary>Settings → AI: the usage, asking for more hours and the workspace's own keys. Closed to guests.</summary>
    public static string? AiSettings(string? appUrl, string slug) => Workspace(appUrl, slug) is { } workspace ? $"{workspace}/settings/ai" : null;
}
