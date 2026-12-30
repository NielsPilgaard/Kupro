using Kupro.Api.Features.Decisions;

namespace Kupro.Tests.Features;

/// <summary>What a decision and a code reference may say (task 091 part 2), without a database.</summary>
public sealed class DecisionRulesTests
{
    private const string Hash = "0123456789abcdef0123456789abcdef01234567";

    [Theory]
    [InlineData("https://github.com/acme/app", "https://github.com/acme/app")]
    [InlineData("https://github.com/acme/app.git", "https://github.com/acme/app")]
    [InlineData("https://someone:ghp_secret@github.com/acme/app.git?token=x", "https://github.com/acme/app")]
    [InlineData("git@github.com:acme/app.git", "https://github.com/acme/app")]
    [InlineData("ssh://git@gitlab.acme.dk:2222/group/sub/app.git", "https://gitlab.acme.dk/group/sub/app")]
    [InlineData("http://git.local:3000/acme/app/", "http://git.local:3000/acme/app")]
    public void A_remote_becomes_a_web_address_without_credentials(string remote, string repo) =>
        CodeReferences.Normalize(new(remote, Hash, "a.cs")).Value!.Repo.ShouldBe(repo);

    [Theory]
    [InlineData("")]
    [InlineData("acme/app")]
    [InlineData(@"C:\code\app")]
    [InlineData("C:/code/app")]
    [InlineData("file:///code/app")]
    [InlineData("javascript://github.com/acme/app")]
    [InlineData("https://github.com")]
    public void A_repo_that_is_no_remote_is_refused(string remote) => RefusedCode(new(remote, Hash, "a.cs"), "repo");

    [Theory]
    [InlineData("0123456")]
    [InlineData("main")]
    [InlineData("zz23456789abcdef0123456789abcdef01234567")]
    public void Only_a_full_hash_is_a_commit(string commit) => RefusedCode(new("https://github.com/acme/app", commit, "a.cs"), "commit");

    [Theory]
    [InlineData("/etc/passwd")]
    [InlineData("../a.cs")]
    [InlineData("src//a.cs")]
    [InlineData("")]
    public void A_path_stays_in_the_repository(string path) => RefusedCode(new("https://github.com/acme/app", Hash, path), "path");

    [Theory]
    [InlineData("0")]
    [InlineData("20-10")]
    [InlineData("ten")]
    public void Lines_are_a_line_or_a_range(string lines) => RefusedCode(new("https://github.com/acme/app", Hash, "a.cs", lines), "lines");

    [Theory]
    [InlineData("https://github.com/acme/app", "L10-L20", "https://github.com/acme/app/blob/" + Hash + "/src/a%20b.cs#L10-L20")]
    [InlineData("https://github.com/acme/app", "10-10", "https://github.com/acme/app/blob/" + Hash + "/src/a%20b.cs#L10")]
    [InlineData("https://github.com/acme/app", null, "https://github.com/acme/app/blob/" + Hash + "/src/a%20b.cs")]
    [InlineData("https://gitlab.com/acme/app", "10-20", "https://gitlab.com/acme/app/-/blob/" + Hash + "/src/a%20b.cs#L10-20")]
    [InlineData("https://gitlab.acme.dk/acme/app", "7", "https://gitlab.acme.dk/acme/app/-/blob/" + Hash + "/src/a%20b.cs#L7")]
    [InlineData("https://codeberg.org/acme/app", "7", null)]
    [InlineData("https://notgithub.com/acme/app", "7", null)]
    public void A_reference_links_to_its_lines_at_its_commit(string repo, string? lines, string? url) =>
        CodeReferences.WithUrl(CodeReferences.Normalize(new(repo, Hash.ToUpperInvariant(), @".\src\a b.cs", lines)).Value!).Url.ShouldBe(url);

    [Fact]
    public void A_proposal_needs_two_options_with_what_each_gives_and_costs()
    {
        DecisionRules.Read(Proposal()).Error.ShouldBeNull();
        Refused(Proposal() with { Options = [Option("Only one")] }, "One option is not a decision");
        Refused(Proposal() with { Options = [Option("A"), new("B", "Fast", " ")] }, "options[1].costs is missing");
        Refused(Proposal() with { Question = " " }, "question is missing");
        Refused(Proposal() with { Proposal = new("C", "Best") }, "proposal.option must be the letter of an option, A to B");
        Refused(Proposal() with { Proposal = null! }, "proposal.option");
        Refused(Proposal() with { Question = new string('x', 501) }, "the most is 500");
        Refused(Proposal() with { Code = [new("nowhere", Hash, "a.cs")] }, "code[0]: repo");
    }

    [Fact]
    public void New_options_need_a_proposal_since_the_letters_may_move()
    {
        var current = DecisionRules.Read(Proposal()).Value!;

        DecisionRules.Apply(current, new(Options: [Option("New"), Option("Old")])).Error!.Detail.ShouldContain("options need proposal");
        DecisionRules.Apply(current, new(Proposal: new("b", "Cheaper"))).Value!.Proposal.ShouldBe(new DecisionProposal("B", "Cheaper"));
        DecisionRules.Apply(current with { RevisitIf = "It gets slow" }, new(RevisitIf: "")).Value!.RevisitIf.ShouldBeNull();
    }

    [Fact]
    public void An_outcome_is_an_option_or_words_never_both_and_has_a_reason()
    {
        DecisionOption[] options = [Option("Postgres"), Option("Redis")];

        DecisionRules.Pick(options, new("Fewer parts", "a")).Value.ShouldBe(new PickedOutcome("A", "Postgres", "Fewer parts"));
        DecisionRules.Pick(options, new("Neither is needed", Text: "No cache")).Value.ShouldBe(new PickedOutcome(null, "No cache", "Neither is needed"));
        foreach (var bad in new DecideRequest[] { new("Why"), new("Why", "A", "No cache"), new("Why", "C"), new(" ", "A") })
        {
            DecisionRules.Pick(options, bad).Error!.Code.ShouldBe("invalid_decision");
        }
    }

    [Theory]
    [InlineData("D1", null, 1)]
    [InlineData("KUP-12 d3", "KUP-12", 3)]
    [InlineData("KUP-12", null, null)]
    [InlineData("D0", null, null)]
    public void A_decision_is_cited_by_number_with_or_without_its_issue(string reference, string? key, int? number)
    {
        var parsed = DecisionRules.ParseReference(reference);
        (parsed?.Key, parsed?.Number).ShouldBe((key, number));
    }

    private static DecisionOption Option(string title) => new(title, "Something", "Something else");

    private static ProposeDecisionRequest Proposal() => new("Where does the cache live?", "It is hard to move.", [Option("Postgres"), Option("Redis")], new("A", "Fewer parts"));

    private static void RefusedCode(CodeReference reference, string field) => CodeReferences.Normalize(reference).Error!.Detail.ShouldStartWith(field);

    private static void Refused(ProposeDecisionRequest request, string detail) => DecisionRules.Read(request).Error!.Detail.ShouldContain(detail);
}
