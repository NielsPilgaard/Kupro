using Kupro.Api.Data;
using Kupro.Api.Features.Issues;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kupro.Api.Features.Feedback;

/// <summary>
/// Kupro's own feedback button (task 047 §5). It relays to the same intake as every other site, with the key in
/// <see cref="FeedbackOptions.Key"/> and this server's public address as the site, so the operator's Owners set it up,
/// move it and stop it in Settings → Feedback like any other. The reporter is the session, never the body.
/// </summary>
public sealed class OwnFeedbackService(
    IDbContextFactory<KuproDbContext> dbFactory,
    FeedbackIntakeService intake,
    IOptions<FeedbackOptions> options,
    IConfiguration configuration)
{
    private const int MaxName = 100;

    private string? Site => configuration["Api:PublicUrl"];

    /// <summary>The button, or none: no key here, a stopped one, or one that doesn't allow this server's address.</summary>
    public async Task<OwnFeedbackResponse> ButtonAsync(CancellationToken ct) =>
        new(string.IsNullOrWhiteSpace(options.Value.Key)
            ? null
            : (await intake.ConfigAsync(options.Value.Key, Site, ct, allowedOnly: true)).Value);

    public async Task<IssueResult<FeedbackReceived>> SendAsync(Guid userId, FeedbackRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.Value.Key))
        {
            return Off;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.DisplayName, u.Email, u.EmailVerified }).SingleAsync(ct);
        var name = user.DisplayName.Length <= MaxName ? user.DisplayName : user.DisplayName[..MaxName];
        // Counted per person, not per address: colleagues often share one.
        var sent = await intake.SendAsync(options.Value.Key, Site, $"user:{userId}", request with
        {
            Reporter = new FeedbackReporter(userId.ToString(), name, user.Email),
            // Kupro's own redaction, always: a copy from the browser isn't another server's word.
            DescriptionRedacted = null,
        }, ct, user.EmailVerified);
        // The key is the operator's to fix, and nothing the reporter can act on.
        return sent.Error is { Code: "feedback_key_invalid" or "origin_not_allowed" } ? Off : sent;
    }

    private static IssueError Off => new("feedback_off", "This server takes no feedback about Kupro.");
}
