using System.Threading.RateLimiting;
using Kupro.Api.Auth;
using Kupro.Api.Common;
using Microsoft.AspNetCore.RateLimiting;

namespace Kupro.Api.Features.Imports;

/// <summary>
/// One import file at a time per person: each is held on the API's temp disk while it is read, and may be
/// <see cref="MaxBytes"/>.
/// </summary>
public sealed class ImportUploadPolicy : IRateLimiterPolicy<Guid>
{
    public const string Name = "import-upload";

    /// <summary>The web proxy has the same limit (web/nginx.conf).</summary>
    public const long MaxBytes = 2L << 30;

    public Func<OnRejectedContext, CancellationToken, ValueTask>? OnRejected { get; } = static (context, ct) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        return new ValueTask(context.HttpContext.Response.WriteAsJsonAsync(new
        {
            type = Problems.TypePrefix + "upload_in_progress",
            title = "Too Many Requests",
            status = StatusCodes.Status429TooManyRequests,
            code = "upload_in_progress",
            detail = "You are already uploading an import file. Wait for it to finish, then try again.",
        }, options: null, contentType: "application/problem+json", ct));
    };

    public RateLimitPartition<Guid> GetPartition(HttpContext httpContext) =>
        RateLimitPartition.GetConcurrencyLimiter(httpContext.User.GetUserId(), static _ => new ConcurrencyLimiterOptions { PermitLimit = 1, QueueLimit = 0 });
}
