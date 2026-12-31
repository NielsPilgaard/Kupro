using System.CommandLine;
using System.Reflection;
using Kupro.Cli.Api.Models;

namespace Kupro.Cli.Commands;

/// <summary>issue review, comment resolve|reopen (task 091).</summary>
internal static class ReviewCommands
{
    public static Command Review()
    {
        var key = new Argument<string?>("key") { Description = "Issue key, e.g. KUP-12.", Arity = ArgumentArity.ZeroOrOne };
        var since = new Option<int?>("--since") { Description = "A version you have read: also shows what changed since." };
        var submit = new Option<string?>("--submit") { Description = "Hand in a review from this JSON file, or - for stdin. --schema shows its shape." };
        var schema = new Option<bool>("--schema") { Description = "Print the JSON schema of a review, for an agent's structured output (codex exec --output-schema)." };
        return new ApiCommand("review",
            "Print what a reviewer needs to read an issue, as Markdown (JSON only with --json), or hand in a review with --submit.", "getReview", "submitReview")
            { key, since, submit, schema }.Handle(async (c, ct) =>
        {
            if ((c.Get(schema) && (c.Get(key) is not null || c.Get(submit) is not null || c.Get(since) is not null))
                || (c.Get(submit) is not null && c.Get(since) is not null))
            {
                throw new CliException("Do one thing at a time: read with --since, hand in with --submit, or print the --schema on its own.");
            }

            if (c.Get(schema))
            {
                await c.Out.Writer.WriteLineAsync(Schema().AsMemory(), ct);
                return;
            }

            var asked = c.Get(key) ?? throw new CliException("Which issue? Give its key, e.g. `kupro issue review KUP-12`.");
            if (c.Get(submit) is { } file)
            {
                var request = await IssueCommands.ReadJsonAsync(file, SubmitReviewRequest.CreateFromDiscriminatorValue, ct);
                var review = (await (await c.InWorkspaceAsync(ct)).Issues[asked].Review.PostAsync(request, cancellationToken: ct))!;
                var blocking = (review.Findings ?? []).Count(f => f.Finding?.Blocking == true);
                await c.Out.DoneAsync(review, $"Reviewed {review.Key} at version {review.Version}: {Findings(review.Findings?.Count ?? 0, blocking)}."
                    + (review.CurrentVersion > review.Version ? $" Its description is at version {review.CurrentVersion} now: kupro issue diff {review.Key} --from {review.Version}" : ""));
                return;
            }

            var document = (await (await c.InWorkspaceAsync(ct)).Issues[asked].Review.GetAsync(r => r.QueryParameters.Since = c.Get(since), ct))!;
            if (c.Parse.GetValue(Cli.JsonOption))
            {
                await c.Out.DoneAsync(document, "");
                return;
            }

            // Also when piped, unlike other commands: an agent reads it there, and Markdown inside JSON is hard to read.
            await c.Out.Writer.WriteAsync(document.Markdown.AsMemory(), ct);
        });
    }

    /// <summary>Subcommands that hang off <c>comment</c>, since a finding is one.</summary>
    public static IEnumerable<Command> CommentSubcommands() => [Resolve(), Reopen()];

    private static Command Resolve()
    {
        var id = FindingArgument();
        var reply = new Option<string?>("--reply", "-r") { Description = "What was done about it, or why nothing was." };
        return new ApiCommand("resolve", "Resolve a review's finding.", "resolveFinding") { id, reply }.Handle(async (c, ct) =>
        {
            var finding = await (await c.InWorkspaceAsync(ct)).Comments[c.Get(id)].Resolution.PutAsync(
                new ResolveFindingRequest { Reply = c.Get(reply) }, cancellationToken: ct);
            await c.Out.DoneAsync(finding!, $"Resolved the finding on {finding!.IssueKey}.");
        });
    }

    private static Command Reopen()
    {
        var id = FindingArgument();
        return new ApiCommand("reopen", "Reopen a resolved finding. The reply goes.", "reopenFinding") { id }.Handle(async (c, ct) =>
        {
            var finding = await (await c.InWorkspaceAsync(ct)).Comments[c.Get(id)].Resolution.DeleteAsync(cancellationToken: ct);
            await c.Out.DoneAsync(finding!, $"Reopened the finding on {finding!.IssueKey}.");
        });
    }

    /// <summary>How an issue's description fared in review, for <c>issue get</c>.</summary>
    public static string? Describe(IssueDetail issue) => issue.Review is not { } review ? null
        : $"at version {review.Version}{(review.Version < issue.Version ? $", now {issue.Version}" : "")}; {Findings(review.Findings ?? 0, review.Blocking ?? 0)} unresolved";

    /// <summary>What a comment did, for <c>issue activity</c>.</summary>
    public static string Said(FeedItem item) => item.Finding is not { } finding
        ? item.ReviewedVersion is { } version ? $"reviewed version {version}" : "commented"
        : $"found in version {item.ReviewedVersion}{(finding.Decision is { } decision ? $", {decision}" : "")}"
            + $"{(finding.Blocking == true ? " [blocking]" : "")}{(finding.Resolved is not null ? " [resolved]" : finding.Outdated == true ? " [outdated]" : "")}"
            + (finding.Quote is { } quote ? $" about \"{quote}\"" : "");

    internal static string Schema()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Kupro.Cli.review.schema.json")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().TrimEnd();
    }

    private static string Findings(int count, int blocking) => IssueCommands.Count(count, "finding") + (blocking > 0 ? $" ({blocking} blocking)" : "");

    private static Argument<Guid> FindingArgument() => new("id") { Description = "The finding's id, from `kupro issue review`." };
}
