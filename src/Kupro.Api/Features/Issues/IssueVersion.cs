using System.ComponentModel.DataAnnotations;
using Kupro.Api.Common;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kupro.Api.Features.Issues;

/// <summary>
/// A description that has been replaced (task 091). The current one is on the <see cref="Issue"/>, with its number. Not
/// every number has a row: see <see cref="DescriptionRules.IsDropped"/>.
/// </summary>
public sealed class IssueVersion : ITenantOwned
{
    public Guid WorkspaceId { get; set; }
    public Guid IssueId { get; set; }
    public int Number { get; set; }

    /// <summary>Markdown; null when the issue had no description.</summary>
    public string? Body { get; set; }

    /// <summary>Who wrote it, from where and when. Null for a text from before descriptions had versions.</summary>
    public Guid? WrittenById { get; set; }
    public Surface? Via { get; set; }
    public DateTimeOffset? WrittenAt { get; set; }
}

internal sealed class IssueVersionConfiguration : IEntityTypeConfiguration<IssueVersion>
{
    public void Configure(EntityTypeBuilder<IssueVersion> builder)
    {
        builder.HasKey(v => new { v.IssueId, v.Number });
        builder.HasOne<Issue>().WithMany().HasWorkspaceForeignKey(v => v.IssueId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Member>().WithMany().HasWorkspaceForeignKey(v => v.WrittenById).OnDelete(DeleteBehavior.Restrict);
        builder.Property(v => v.Body).HasMaxLength(DescriptionRules.MaxLength);
        builder.Property(v => v.Via).HasConversion<string>().HasMaxLength(8);
    }
}

/// <summary>Replaces one passage of a description.</summary>
/// <param name="Old">Text to replace, exactly as it stands. It must occur once, so include enough around it.</param>
/// <param name="New">What to put there; empty removes the passage.</param>
public sealed record DescriptionEdit(
    [Required, StringLength(DescriptionRules.MaxLength, MinimumLength = 1)] string Old,
    [Required(AllowEmptyStrings = true), StringLength(DescriptionRules.MaxLength)] string New);

/// <param name="Key">The issue's key.</param>
/// <param name="Version">The version this is: the one asked for, or the next one kept when that one's text wasn't.</param>
/// <param name="CurrentVersion">The version the issue is at.</param>
/// <param name="Description">Markdown; null when the issue had no description.</param>
/// <param name="By">Who wrote it. Null, with <c>via</c> and <c>at</c>, for a text from before descriptions had versions.</param>
public sealed record IssueVersionResponse(
    string Key, int Version, int CurrentVersion, string? Description, MemberRef? By, Surface? Via, DateTimeOffset? At);

/// <param name="Key">The issue's key.</param>
/// <param name="From">The older version compared: the one asked for, or the next one kept when that one's text wasn't.</param>
/// <param name="To">The newer version compared, chosen the same way.</param>
/// <param name="CurrentVersion">The version the issue is at.</param>
/// <param name="Diff">Unified diff; empty when no line differs.</param>
public sealed record IssueDiffResponse(string Key, int From, int To, int CurrentVersion, string Diff);

/// <summary>Sent as <c>descriptionChange</c> with <c>description_changed</c>, so the writer can merge and try again.</summary>
/// <param name="Version">The version the issue is at: the next <c>ifVersion</c>.</param>
/// <param name="From">The version the writer had, where the diff starts.</param>
/// <param name="Diff">What changed since, as a unified diff; empty when the writer's version wasn't kept.</param>
/// <param name="Description">The whole current text, only when there is no diff to go by.</param>
public sealed record DescriptionChange(int Version, int From, string Diff, string? Description = null)
{
    /// <summary>What the writer has to work into theirs.</summary>
    internal string Text => Diff.Length > 0 ? Diff : Description ?? "";
}

/// <summary>The rules for description versions (ADR-008), without a database.</summary>
public static class DescriptionRules
{
    public const int MaxLength = 100_000;
    public const int MaxEdits = 50;

    /// <summary>How soon the same writer replaces a text for it not to be kept.</summary>
    public static readonly TimeSpan SameSitting = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Whether the text being replaced is dropped rather than kept: the same person, on the same surface, wrote it
    /// within the last ten minutes. Its number stays used. A reviewed text is kept all the same, or nobody could see what
    /// its findings are about; the caller checks that, since it takes a query.
    /// </summary>
    public static bool IsDropped(Issue replaced, Guid by, Surface via, DateTimeOffset now) =>
        replaced.DescriptionById == by && replaced.DescriptionVia == via && now - replaced.DescriptionAt <= SameSitting;

    /// <summary>The description with every edit applied, in order. Errors name the failing one as <c>descriptionEdits[i]</c>.</summary>
    public static IssueResult<string> Apply(string? description, IReadOnlyList<DescriptionEdit> edits)
    {
        // MCP doesn't check the request's annotations.
        if (edits.Count > MaxEdits)
        {
            return new IssueError("invalid_description_change", $"Send at most {MaxEdits} descriptionEdits.");
        }

        // A text saved from a Windows file has \r\n, which an agent quoting it as it reads would never match.
        var text = TextDiff.PlainNewlines(description ?? "");
        for (var n = 0; n < edits.Count; n++)
        {
            if (edits[n] is not { Old.Length: > 0, New: not null })
            {
                return new IssueError("invalid_description_change", $"descriptionEdits[{n}] needs old, with some text, and new; an empty new removes the text.");
            }

            var old = TextDiff.PlainNewlines(edits[n].Old);
            var at = text.IndexOf(old, StringComparison.Ordinal);
            if (at < 0)
            {
                return new IssueError("description_edit_not_found", $"descriptionEdits[{n}]: that text isn't in the description. Copy it exactly from the current one.");
            }

            if (text.IndexOf(old, at + 1, StringComparison.Ordinal) >= 0)
            {
                return new IssueError("description_edit_ambiguous", $"descriptionEdits[{n}]: that text is in the description more than once. Include more of what is around it.");
            }

            text = string.Concat(text.AsSpan(0, at), TextDiff.PlainNewlines(edits[n].New), text.AsSpan(at + old.Length));
        }

        return text.Length > MaxLength
            ? new IssueError("description_too_long", $"The description would be {text.Length} characters; the most is {MaxLength}.")
            : text;
    }
}
