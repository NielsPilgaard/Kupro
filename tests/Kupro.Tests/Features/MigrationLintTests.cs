using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Kupro.Tests.Features;

/// <summary>
/// ADR-023 §3: a release must run on the next release's schema, so a migration only adds. Dropping or renaming a table
/// or column, or making a column required without a default, needs <c>// contract: &lt;PR&gt;</c> naming the PR that
/// stopped using the old shape (CONTRIBUTING.md).
/// </summary>
public sealed partial class MigrationLintTests
{
    /// <summary>Migrations before this one predate the rule and production.</summary>
    private const string LintFrom = "20261128000000";

    [Fact]
    public void Every_migration_since_the_rule_only_adds_or_names_its_contract_pr()
    {
        var folder = Path.Combine(RepoRoot(), "src", "Kupro.Api", "Data", "Migrations");
        var checkedFiles = Directory.GetFiles(folder, "2*.cs")
            .Where(f => !f.EndsWith(".Designer.cs", StringComparison.Ordinal))
            .Where(f => string.CompareOrdinal(Path.GetFileName(f), LintFrom) >= 0);

        var violations = checkedFiles.SelectMany(f => Violations(File.ReadAllText(f)).Select(v => $"{Path.GetFileName(f)}: {v}"));

        violations.ShouldBeEmpty("expand/contract: add now, remove in a later release with // contract: <PR> (CONTRIBUTING.md)");
    }

    [Theory]
    [InlineData("migrationBuilder.DropTable(name: \"old\");", "DropTable")]
    [InlineData("migrationBuilder.DropColumn(name: \"x\", table: \"t\");", "DropColumn")]
    [InlineData("migrationBuilder.RenameColumn(name: \"a\", table: \"t\", newName: \"b\");", "RenameColumn")]
    [InlineData("migrationBuilder.RenameTable(name: \"a\", newName: \"b\");", "RenameTable")]
    [InlineData("migrationBuilder.AlterColumn<string>(name: \"x\", table: \"t\", nullable: false, oldClrType: typeof(string), oldNullable: true);", "AlterColumn")]
    [InlineData("migrationBuilder.AddColumn<int>(name: \"x\", table: \"t\", nullable: false);", "AddColumn")]
    [InlineData("migrationBuilder.AddColumn<int>(name: \"x\", table: \"t\", type: \"integer\");", "AddColumn")]
    [InlineData("migrationBuilder.AddColumn<int>(name: \"x\", table: \"t\", nullable: false, defaultValue: null);", "AddColumn")]
    [InlineData("migrationBuilder.AddColumn<string>(name: \"x\", table: \"t\", nullable: false, defaultValueSql: null);", "AddColumn")]
    [InlineData("migrationBuilder.AddColumn<int>(name: \"x\", table: \"t\", /* previously nullable: true */ nullable: false);", "AddColumn")]
    public void A_destructive_step_is_reported(string step, string name) =>
        Violations(Up(step)).ShouldHaveSingleItem().ShouldStartWith(name);

    [Theory]
    [InlineData("migrationBuilder.AddColumn<int>(name: \"x\", table: \"t\", nullable: false, defaultValue: 0);")]
    [InlineData("migrationBuilder.AddColumn<string>(name: \"x\", table: \"t\", nullable: true);")]
    [InlineData("migrationBuilder.AddColumn<int>(name: \"x\", table: \"t\", /* example: f(); */ nullable: true);")]
    [InlineData("migrationBuilder.AlterColumn<string>(name: \"x\", table: \"t\", nullable: false, defaultValue: \"\", oldClrType: typeof(string), oldNullable: true);")]
    [InlineData("migrationBuilder.CreateIndex(name: \"ix\", table: \"t\", column: \"x\");")]
    public void An_additive_step_passes(string step) => Violations(Up(step)).ShouldBeEmpty();

    [Fact]
    public void A_contract_comment_allows_it_and_down_is_not_checked()
    {
        Violations("// contract: #123\n" + Up("migrationBuilder.DropColumn(name: \"x\", table: \"t\");")).ShouldBeEmpty();
        Violations(Up("") + "protected override void Down(MigrationBuilder migrationBuilder) { migrationBuilder.DropTable(name: \"t\"); }")
            .ShouldBeEmpty();
    }

    private static string Up(string body) => $"protected override void Up(MigrationBuilder migrationBuilder) {{ {body} }}\n";

    /// <summary>The destructive steps in a migration's <c>Up</c>, unless it names its contract PR.</summary>
    internal static IEnumerable<string> Violations(string source)
    {
        if (Contract().IsMatch(source)) yield break;
        var down = source.IndexOf("void Down(", StringComparison.Ordinal);
        // Comments out, string literals kept: a comment can neither end a step nor supply an argument.
        var up = Comment().Replace(down < 0 ? source : source[..down], m => m.Value[0] == '"' ? m.Value : " ");

        foreach (Match call in Step().Matches(up))
        {
            var (name, args) = (call.Groups[1].Value, call.Groups[2].Value);
            // EF defaults nullable to false, so only an explicit nullable: true is optional.
            var required = !Nullable().IsMatch(args) && !Default().IsMatch(args);
            var bad = name switch
            {
                "DropTable" or "DropColumn" or "RenameTable" or "RenameColumn" => true,
                "AlterColumn" => required && OldNullable().IsMatch(args),
                "AddColumn" => required,
                _ => false,
            };
            if (bad) yield return $"{name}({Name().Match(args).Groups[1].Value})";
        }
    }

    private static string RepoRoot([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", "..", ".."));

    [GeneratedRegex(@"//\s*contract:\s*\S+")]
    private static partial Regex Contract();

    [GeneratedRegex(@"""(?:[^""\\]|\\.)*""|//[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"migrationBuilder\.(\w+)(?:<[^>]+>)?\((.*?)\);", RegexOptions.Singleline)]
    private static partial Regex Step();

    [GeneratedRegex(@"(?<!old)\bnullable:\s*true")]
    private static partial Regex Nullable();

    [GeneratedRegex(@"\boldNullable:\s*true")]
    private static partial Regex OldNullable();

    [GeneratedRegex(@"\b(defaultValue|defaultValueSql|computedColumnSql):\s*(?!null\b)\S")]
    private static partial Regex Default();

    [GeneratedRegex(@"name:\s*""([^""]+)""")]
    private static partial Regex Name();
}
