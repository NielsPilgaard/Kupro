namespace Kupro.Api.Features.Email;

/// <summary>Links to the web app in emails.</summary>
public static class EmailLink
{
    /// <summary>A workspace's page, or null when <c>Api:PublicUrl</c> is unset, as it may be when self-hosted.</summary>
    public static string? Workspace(string? appUrl, string slug) => string.IsNullOrEmpty(appUrl) ? null : $"{appUrl.TrimEnd('/')}/w/{slug}";
}
