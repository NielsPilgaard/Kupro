using System.Net;
using Kupro.Api.Features.Attachments;
using Kupro.Api.Features.Comments;
using Kupro.Api.Features.Decisions;
using Kupro.Api.Features.Exports;
using Kupro.Api.Features.Imports;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Plan;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Workspaces;
using Kupro.Import.Snapshot;
using Kupro.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kupro.Tests.Features;

/// <summary>A Kupro export ZIP as a source: moving a workspace into another (task 023 acceptance, round trip with task 016).</summary>
public sealed partial class ImportCommitTests
{
    [Fact]
    public async Task A_kupro_export_moves_a_workspace_with_its_keys_history_files_sprints_and_milestones()
    {
        // The workspace to move: an import's worth of history, plus work done in Kupro itself.
        var source = History();
        await ImportedAsync(source, await MappingAsync(source) with { MilestoneVersions = ["v1"] }, files: true);
        await EditAsync("WEB-2", new UpdateIssueRequest(Priority: IssuePriority.Urgent));
        await ReadAsync<CommentResponse>(await _client.PostAsJsonAsync(Url("issues/WEB-1/comments"), new CommentRequest("Written in Kupro"), Json.Options, Ct), HttpStatusCode.Created);
        List<CapacityEntry> capacity = [new(new DateOnly(2027, 1, 1), 3), new(new DateOnly(2027, 7, 1), 5.5m)];
        await ReadAsync<List<CapacityEntry>>(await _client.PutAsJsonAsync(Url("projects/WEB/capacity"), new SetCapacityRequest(capacity), Json.Options, Ct));
        var budget = new ProjectBudget(11_000.5m, new DateOnly(2027, 1, 1), new DateOnly(2031, 12, 31));
        await ReadAsync<ProjectBudget>(await _client.PutAsJsonAsync(Url("projects/WEB/budget"), budget, Json.Options, Ct));
        var before = await IssueAsync("WEB-2");
        foreach (var title in new[] { "Third", "Fourth" })
        {
            await ReadAsync<IssueDetail>(await _client.PostAsJsonAsync(Url("issues"), new CreateIssueRequest("WEB", title), Json.Options, Ct), HttpStatusCode.Created);
        }

        // An import wrote the first text, so its first change keeps it; the two after are one sitting, so the middle one is dropped.
        var imported = (await IssueAsync("WEB-1")).Description;
        foreach (var text in new[] { "Second", "Third", "Fourth" })
        {
            await EditAsync("WEB-1", new UpdateIssueRequest(Description: text));
        }

        await EditAsync("WEB-3", new UpdateIssueRequest(Description: "Only its number moves"));

        // A reopened decision that is open again, and one on another issue that replaces a decided one.
        ProposeDecisionRequest Question(string question) => new(question, "It is hard to move.",
            [new("Postgres", "One thing to run", "Slower"), new("Redis", "Fast", "One more thing to run")], new("A", "Fewer parts"));
        async Task DecisionAsync(string path, object request, HttpMethod method, HttpStatusCode status = HttpStatusCode.OK)
        {
            using var message = new HttpRequestMessage(method, Url(path)) { Content = JsonContent.Create(request, options: Json.Options) };
            var response = await _client.SendAsync(message, Ct);
            response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync(Ct));
        }

        await DecisionAsync("issues/WEB-3/decisions", new ProposeDecisionsRequest(
            [Question("Where does it live?") with { RevisitIf = "It gets slow", Code = [new("https://github.com/acme/app", new string('a', 40), "a.cs", "1-2")] }, Question("Which queue?")]),
            HttpMethod.Post, HttpStatusCode.Created);
        await DecisionAsync("issues/WEB-3/decisions/D1/outcome", new DecideRequest("Fewer parts", "A"), HttpMethod.Put);
        await DecisionAsync("issues/WEB-3/decisions/D2/outcome", new DecideRequest("For now", Text: "No queue"), HttpMethod.Put);
        await DecisionAsync("issues/WEB-3/decisions/D2/outcome", new { }, HttpMethod.Delete);
        await DecisionAsync("issues/WEB-1/decisions", new ProposeDecisionsRequest([Question("Still there?") with { Replaces = "WEB-3 D1" }]), HttpMethod.Post, HttpStatusCode.Created);
        await DecisionAsync("issues/WEB-1/decisions/D1/outcome", new DecideRequest("It got slow", "B"), HttpMethod.Put);

        // A review of a text that was replaced since: one finding about a decision, one resolved, one whose words are gone.
        var review = await ReadAsync<SubmittedReview>(await _client.PostAsJsonAsync(Url("issues/WEB-3/review"), new SubmitReviewRequest(2, "Read it all",
        [
            new("One more backup.", "One more thing to run", "D1", [new("https://github.com/acme/app", new string('a', 40), "a.cs", "1-2")], Blocking: true),
            new("Fixed since."),
            new("Why only that?", "Only its number"),
        ]), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<CommentResponse>(await _client.PutAsJsonAsync(Url($"comments/{review.Findings[1].Id}/resolution"), new ResolveFindingRequest("Done"), Json.Options, Ct));
        await EditAsync("WEB-3", new UpdateIssueRequest(Description: "Rewritten since"));

        await ReadAsync<IssueSummary>(await _client.PostAsJsonAsync(Url("issues/WEB-4/move"), new MoveIssueRequest(Before: "WEB-3"), Json.Options, Ct));

        var zip = Path.GetTempFileName();
        try
        {
            await WithDbAsync(async db =>
            {
                await using var file = File.Create(zip);
                await ExportWriter.WriteAsync(file, db, Factory.Services.GetRequiredService<ObjectStorage>(), DateTimeOffset.UtcNow, Ct);
            });

            // Into a new, empty workspace.
            (_client, _workspace, _) = await NewWorkspaceAsync("Moved");
            _owner = (await GetAsync<List<MemberResponse>>(_client, Url("members"))).Single().Id;
            var import = (await WithImportsAsync(s => s.CreateAsync(new CreateImportRequest(SourceKinds.Kupro), Ct))).Value!.Id;
            var described = await WithImportsAsync(s => s.StoreExportAsync(import, zip, Ct));
            described.Error.ShouldBeNull();
            described.Value!.Projects.Select(p => p.Key).ShouldBe(["OPS", "WEB"], ignoreOrder: true);

            var mapping = (await WithImportsAsync(s => s.ProposeMappingAsync(import, Ct))).Value!;
            await WithDbAsync(async db =>
                await db.WorkspaceImports.Where(i => i.Id == import).ExecuteUpdateAsync(s => s.SetProperty(i => i.Mapping, mapping.ToJson()), Ct));
            var plan = await DryRunAsync(import);
            plan.EffortByProject.Single(e => e.Project == "WEB").Capacity.ShouldBe(capacity);
            var run = await RunAsync(import, ImportRunKind.Commit);
            run.State.ShouldBe(ImportRunState.Succeeded, run.Error);
        }
        finally
        {
            File.Delete(zip);
        }

        var moved = await IssueAsync("WEB-2");
        (moved.Title, moved.Type, moved.State, moved.Priority, moved.Effort, moved.DueDate).ShouldBe((before.Title, before.Type, before.State, before.Priority, before.Effort, before.DueDate));
        moved.Parent!.Key.ShouldBe("WEB-1");
        moved.Labels.ShouldBe(before.Labels);
        moved.CreatedAt.ShouldBe(before.CreatedAt);
        (await IssueAsync("OPS-1")).Title.ShouldBe("Rotate keys");
        (await GetAsync<List<CapacityEntry>>(_client, Url("projects/WEB/capacity"))).ShouldBe(capacity);
        (await GetAsync<ProjectResponse>(_client, Url("projects/WEB"))).Budget.ShouldBe(budget);
        (await GetAsync<ProjectResponse>(_client, Url("projects/OPS"))).Budget.ShouldBeNull("a project without a budget gets none");

        var spec = await IssueAsync("WEB-1");
        spec.Description!.ShouldStartWith("Fourth");
        spec.Version.ShouldBe(4);
        var first = await GetAsync<IssueVersionResponse>(_client, Url("issues/WEB-1/versions/1"));
        (first.Version, first.Description).ShouldBe((1, imported));
        (await GetAsync<IssueVersionResponse>(_client, Url("issues/WEB-1/versions/2"))).Version.ShouldBe(4, "the texts in between were dropped before the move");
        var noted = await IssueAsync("WEB-3");
        noted.Description!.ShouldStartWith("Rewritten since");
        noted.Version.ShouldBe(3);
        var reviewed = await GetAsync<IssueVersionResponse>(_client, Url("issues/WEB-3/versions/2"));
        (reviewed.Version, reviewed.Description).ShouldBe((2, "Only its number moves"));

        var decisions = await GetAsync<List<DecisionResponse>>(_client, Url("issues/WEB-3/decisions"));
        decisions.Select(d => (d.Number, d.State, d.Question, d.ReplacedBy)).ShouldBe(
            [("D1", DecisionState.Replaced, "Where does it live?", "WEB-1 D1"), ("D2", DecisionState.Open, "Which queue?", null)]);
        (decisions[0].Outcome!.Text, decisions[0].Outcome!.Reason, decisions[0].RevisitIf, decisions[0].Code.Single().Lines).ShouldBe(("Postgres", "Fewer parts", "It gets slow", "1-2"));
        decisions[1].Earlier.ShouldHaveSingleItem().Outcome.Text.ShouldBe("No queue");
        (await GetAsync<List<DecisionResponse>>(_client, Url("issues/WEB-1/decisions"))).Single().Outcome!.Option.ShouldBe("B");

        noted.Review.ShouldBe(new ReviewBrief(2, 2, 1));
        var reviews = (await GetAsync<List<Kupro.Api.Features.Activity.FeedItem>>(_client, Url("issues/WEB-3/activity"))).Where(f => f.Finding is not null).ToList();
        reviews.ShouldAllBe(f => f.ReviewedVersion == 2);
        reviews.Select(f => f.Finding!.Review).Distinct().ShouldHaveSingleItem();
        var findings = reviews.ToDictionary(f => f.Body!, f => f.Finding!);
        var costly = findings["One more backup."];
        (costly.Quote, costly.Decision, costly.Blocking, costly.Outdated, costly.Code.Single().Lines, costly.Resolved).ShouldBe(("One more thing to run", "D1", true, false, "1-2", null));
        findings["Fixed since."].Resolved!.Reply.ShouldBe("Done");
        findings["Why only that?"].Outdated.ShouldBeTrue();

        Guid file = default;
        await WithDbAsync(async db =>
        {
            (await db.Comments.Select(c => c.Body).ToListAsync(Ct)).ShouldContain("Written in Kupro");
            (await db.Comments.CountAsync(Ct)).ShouldBe(6);
            (await db.Reviews.Select(r => new { r.Version, r.Summary }).SingleAsync(Ct)).ShouldBe(new { Version = 2, Summary = "Read it all" });
            (await db.Sprints.Select(s => s.Name).ToListAsync(Ct)).ShouldBe(["Sprint 1"]);
            (await db.Milestones.Select(m => m.Name).ToListAsync(Ct)).ShouldBe(["1.0"]);
            file = (await db.Attachments.SingleAsync(Ct)).Id;
            before.SprintId.ShouldNotBeNull();
            moved.SprintId.ShouldBe(await db.Sprints.Select(s => (Guid?)s.Id).SingleAsync(Ct));
            var ranks = await db.Issues.Where(i => i.Key == "WEB-3" || i.Key == "WEB-4").ToDictionaryAsync(i => i.Key, i => i.Rank, Ct);
            ranks["WEB-4"].ShouldBeLessThan(ranks["WEB-3"], "the board order comes along");
        });
        moved.Description!.ShouldContain($"attachment:{file}");
        await using var stored = await Factory.Services.GetRequiredService<ObjectStorage>().OpenReadAsync($"{_workspace.Id}/{file}", Ct);
        stored.ShouldNotBeNull();

        var feed = await GetAsync<List<Kupro.Api.Features.Activity.FeedItem>>(_client, Url("issues/WEB-2/activity"));
        feed.ShouldContain(f => f.Changes.Any(c => c.Field == "priority" && c.To == "urgent"), "the history made in Kupro comes along");
    }

    [Fact]
    public async Task A_source_budget_lands_on_a_project_the_import_creates_unless_Kupro_would_refuse_it()
    {
        var description = Description() with
        {
            Projects =
            [
                new SourceProject { Id = "p", Key = "WEB", Name = "Web", Budget = new SourceBudget { Hours = 400, From = new DateOnly(2027, 1, 1), To = new DateOnly(2027, 12, 31) } },
                new SourceProject { Id = "q", Key = "APP", Name = "App", Budget = new SourceBudget { Hours = 400, From = new DateOnly(2027, 1, 1) } },
                new SourceProject { Id = "r", Key = "OPS", Name = "Ops", Budget = new SourceBudget { Hours = 0 } },
            ],
        };
        var source = new FakeConnector(description);
        source.Records.AddRange([Item("a", key: "WEB-1"), Item("b", key: "APP-1", project: "q"), Item("c", key: "OPS-1", project: "r")]);

        await ImportedAsync(source);

        (await GetAsync<ProjectResponse>(_client, Url("projects/WEB"))).Budget.ShouldBe(new ProjectBudget(400, new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31)));
        (await GetAsync<ProjectResponse>(_client, Url("projects/APP"))).Budget.ShouldBeNull("a period needs both days");
        (await GetAsync<ProjectResponse>(_client, Url("projects/OPS"))).Budget.ShouldBeNull("a budget needs hours");
    }

    [Fact]
    public async Task An_existing_project_keeps_its_own_budget()
    {
        await ReadAsync<ProjectResponse>(await _client.PostAsJsonAsync(Url("projects"), new CreateProjectRequest("WEB", "Web"), Json.Options, Ct), HttpStatusCode.Created);
        var own = new ProjectBudget(50);
        await ReadAsync<ProjectBudget>(await _client.PutAsJsonAsync(Url("projects/WEB/budget"), own, Json.Options, Ct));
        var description = Description() with { Projects = [new SourceProject { Id = "p", Key = "WEB", Name = "Web", Budget = new SourceBudget { Hours = 400 } }] };
        var source = new FakeConnector(description);
        source.Records.Add(Item("a", key: "WEB-1"));

        await ImportedAsync(source, await MappingAsync(source) with { Projects = new Dictionary<string, ProjectTarget> { ["p"] = new("WEB", "Web", Existing: true) } });

        (await GetAsync<ProjectResponse>(_client, Url("projects/WEB"))).Budget.ShouldBe(own);
    }
}
