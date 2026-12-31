using System.Net;
using System.Runtime.CompilerServices;
using Kupro.Api.Data;
using Kupro.Api.Features.Activity;
using Kupro.Api.Features.Attachments;
using Kupro.Api.Features.Comments;
using Kupro.Api.Features.Imports;
using Kupro.Api.Features.Issues;
using Kupro.Api.Features.Meetings;
using Kupro.Api.Features.Projects;
using Kupro.Api.Features.Workspaces;
using Kupro.Api.Tenancy;
using Kupro.Import;
using Kupro.Import.Snapshot;
using Kupro.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kupro.Tests.Features;

/// <summary>Invites, Undo and Finish (task 023, ADR-019 People and Re-runs and conflicts).</summary>
public sealed partial class ImportCommitTests
{
    private async Task<T> WithImportsAsync<T>(Func<ImportService, Task<T>> use)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<WorkspaceContext>();
        context.SetForSystem(_workspace.Id);

        // As the owner, the way the REST surface will call it.
        using var owner = context.ActAs(_owner, Kupro.Api.Features.Activity.Surface.Api, Guid.Empty);
        return await use(scope.ServiceProvider.GetRequiredService<ImportService>());
    }

    [Fact]
    public async Task Undo_removes_everything_the_import_made_and_nothing_else()
    {
        await ReadAsync<ProjectResponse>(await _client.PostAsJsonAsync(Url("projects"), new CreateProjectRequest("OWN", "Ours"), Json.Options, Ct), HttpStatusCode.Created);
        await ReadAsync<IssueDetail>(await _client.PostAsJsonAsync(Url("issues"), new CreateIssueRequest("OWN", "Native", Labels: ["payments"]), Json.Options, Ct), HttpStatusCode.Created);
        var source = History();
        var import = await AddImportAsync(source, await MappingAsync(source) with { MilestoneVersions = ["v1"] }, files: true);
        (await RunAsync(import, ImportRunKind.Commit)).State.ShouldBe(ImportRunState.Succeeded);
        await EditAsync("WEB-2", new UpdateIssueRequest(Title: "Edited here"));
        Guid file = default;
        await WithDbAsync(async db => file = (await db.Attachments.SingleAsync(Ct)).Id);

        var check = await WithImportsAsync(s => s.CheckUndoAsync(import, Ct));
        check.Value!.Edited.ShouldBe(["WEB-2"]);
        check.Value.BlockerCount.ShouldBe(0);

        var undone = await WithImportsAsync(s => s.UndoAsync(import, Ct));

        undone.Value!.Undone.ShouldBeTrue();
        undone.Value.Issues.ShouldBe(3);
        await WithDbAsync(async db =>
        {
            (await db.Issues.Select(i => i.Key).ToListAsync(Ct)).ShouldBe(["OWN-1"]);
            (await db.Projects.Select(p => p.Key).ToListAsync(Ct)).ShouldBe(["OWN"]);
            (await db.Labels.Select(l => l.Name).ToListAsync(Ct)).ShouldBe(["payments"], "a label native work uses stays");
            (await db.Members.CountAsync(m => m.Status == MemberStatus.Placeholder, Ct)).ShouldBe(0);
            (await db.Sprints.CountAsync(Ct)).ShouldBe(0);
            (await db.Milestones.CountAsync(Ct)).ShouldBe(0);
            (await db.Comments.CountAsync(Ct)).ShouldBe(0);
            (await db.Attachments.CountAsync(Ct)).ShouldBe(0);
            (await db.ImportedItems.CountAsync(Ct)).ShouldBe(0);
            (await db.WorkspaceImports.SingleAsync(i => i.Id == import, Ct)).State.ShouldBe(ImportState.Undone);
        });
        (await Factory.Services.GetRequiredService<ObjectStorage>().SizeAsync($"{_workspace.Id}/{file}", Ct)).ShouldBeNull();
        (await WithImportsAsync(s => s.QueueAsync(import, ImportRunKind.Commit, Ct))).Error!.Code.ShouldBe("import_closed");
    }

    [Fact]
    public async Task Undo_waits_while_records_the_import_did_not_make_point_at_its_issues()
    {
        var import = await ImportedAsync(Source(Item("a", key: "WEB-1"), Item("b", key: "WEB-2")));
        var comment = await ReadAsync<CommentResponse>(await _client.PostAsJsonAsync(Url("issues/WEB-1/comments"), new CommentRequest("Native"), Json.Options, Ct), HttpStatusCode.Created);
        (await _client.PostAsJsonAsync(Url("issues/WEB-1/relations"), new AddRelationRequest(RelationKind.Blocks, "WEB-2"), Json.Options, Ct)).EnsureSuccessStatusCode();

        var refused = await WithImportsAsync(s => s.UndoAsync(import, Ct));

        refused.Value!.Undone.ShouldBeFalse();
        refused.Value.Check.Blockers.Select(b => (b.Kind, b.IssueKey)).ShouldBe([("comment", "WEB-1"), ("relation", "WEB-1")], ignoreOrder: true);
        await WithDbAsync(async db => (await db.Issues.CountAsync(Ct)).ShouldBe(2));

        (await _client.DeleteAsync(Url($"comments/{comment.Id}"), Ct)).EnsureSuccessStatusCode();
        await WithDbAsync(async db => await db.IssueRelations.ExecuteDeleteAsync(Ct));
        (await WithImportsAsync(s => s.UndoAsync(import, Ct))).Value!.Undone.ShouldBeTrue();
    }

    [Fact]
    public async Task Undo_waits_for_a_review_handed_in_here_and_lists_it_once()
    {
        var import = await ImportedAsync(Source(Item("a", key: "WEB-1")));
        var review = await ReadAsync<SubmittedReview>(await _client.PostAsJsonAsync(Url("issues/WEB-1/review"),
            new SubmitReviewRequest(1, "Read it", [new("It grows."), new("It leaks.")]), Json.Options, Ct), HttpStatusCode.Created);

        var refused = (await WithImportsAsync(s => s.UndoAsync(import, Ct))).Value!;

        refused.Undone.ShouldBeFalse();
        refused.Check.Blockers.Select(b => (b.Kind, b.Id)).ShouldBe([("review", review.Id)]);
    }

    [Fact]
    public async Task Undo_waits_for_a_review_that_is_being_handed_in()
    {
        var import = await ImportedAsync(Source(Item("a", key: "WEB-1")));
        var review = Guid.CreateVersion7();
        Task<IssueResult<ImportUndoResult>> undo = null!;
        await WithDbAsync(db => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(Ct);
            var issue = await db.Issues.Select(i => i.Id).SingleAsync(Ct);
            db.Reviews.Add(new Review { Id = review, WorkspaceId = _workspace.Id, IssueId = issue, AuthorId = _owner, Via = Surface.Web, Version = 1, Summary = "Read it", CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(Ct);
            undo = WithImportsAsync(s => s.UndoAsync(import, Ct));
            await BlockedByAsync(db, "undo waits for the review");
            await tx.CommitAsync(Ct);
        }));

        var refused = (await undo).Value!;
        refused.Undone.ShouldBeFalse();
        refused.Check.Blockers.Select(b => (b.Kind, b.Id)).ShouldBe([("review", review)]);
    }

    [Fact]
    public async Task Undo_waits_for_an_imported_finding_someone_resolved_here()
    {
        var source = Source(Item("a", key: "WEB-1"));
        source.Records.Add(new SourceComment { Id = "r", Item = "a", Body = "Read it.", Markup = MarkupKind.Markdown, Created = Created, ReviewedVersion = 1 });
        source.Records.Add(new SourceComment { Id = "f", Item = "a", Body = "It grows.", Markup = MarkupKind.Markdown, Created = Created, Review = "r", Finding = new SourceFinding() });
        var import = await ImportedAsync(source);
        var id = (await GetAsync<List<FeedItem>>(_client, Url("issues/WEB-1/activity"))).Single(f => f.Finding is not null).Id;
        (await _client.PutAsJsonAsync(Url($"comments/{id}/resolution"), new ResolveFindingRequest("Capped"), Json.Options, Ct)).EnsureSuccessStatusCode();

        var refused = (await WithImportsAsync(s => s.UndoAsync(import, Ct))).Value!;

        refused.Undone.ShouldBeFalse();
        refused.Check.Blockers.Select(b => (b.Kind, b.Id)).ShouldBe([("comment", id)]);
        (await _client.DeleteAsync(Url($"comments/{id}/resolution"), Ct)).EnsureSuccessStatusCode();
        (await WithImportsAsync(s => s.UndoAsync(import, Ct))).Value!.Undone.ShouldBeTrue();
    }

    [Fact]
    public async Task Undo_waits_for_a_resolution_that_is_being_saved()
    {
        var source = Source(Item("a", key: "WEB-1"));
        source.Records.Add(new SourceComment { Id = "r", Item = "a", Body = "Read it.", Markup = MarkupKind.Markdown, Created = Created, ReviewedVersion = 1 });
        source.Records.Add(new SourceComment { Id = "f", Item = "a", Body = "It grows.", Markup = MarkupKind.Markdown, Created = Created, Review = "r", Finding = new SourceFinding() });
        var import = await ImportedAsync(source);
        Task<IssueResult<ImportUndoResult>> undo = null!;
        await WithDbAsync(db => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(Ct);
            await db.Comments.ExecuteUpdateAsync(s => s
                .SetProperty(c => c.ResolvedById, c => c.AuthorId).SetProperty(c => c.ResolvedVia, Surface.Web).SetProperty(c => c.ResolvedAt, Created.ToUniversalTime()), Ct);
            undo = WithImportsAsync(s => s.UndoAsync(import, Ct));
            await Task.Delay(500, Ct);
            undo.IsCompleted.ShouldBeFalse();
            await tx.CommitAsync(Ct);
        }));

        (await undo).Value!.Undone.ShouldBeFalse();
    }

    [Fact]
    public async Task Undo_waits_for_a_finding_that_came_in_resolved_and_was_reopened_here()
    {
        var source = Source(Item("a", key: "WEB-1"));
        source.Records.Add(new SourceComment { Id = "r", Item = "a", Body = "Read it.", Markup = MarkupKind.Markdown, Created = Created, ReviewedVersion = 1 });
        source.Records.Add(new SourceComment
        {
            Id = "f",
            Item = "a",
            Body = "It grows.",
            Markup = MarkupKind.Markdown,
            Created = Created,
            Review = "r",
            Finding = new SourceFinding { Resolved = Created },
        });
        var import = await ImportedAsync(source);
        var id = (await GetAsync<List<FeedItem>>(_client, Url("issues/WEB-1/activity"))).Single(f => f.Finding is not null).Id;
        (await WithImportsAsync(s => s.CheckUndoAsync(import, Ct))).Value!.Blockers.ShouldBeEmpty();
        (await _client.DeleteAsync(Url($"comments/{id}/resolution"), Ct)).EnsureSuccessStatusCode();

        var refused = (await WithImportsAsync(s => s.UndoAsync(import, Ct))).Value!;

        refused.Undone.ShouldBeFalse();
        refused.Check.Blockers.Select(b => (b.Kind, b.Id)).ShouldBe([("comment", id)]);
    }

    [Fact]
    public async Task Undo_waits_for_a_meeting_proposal_nobody_has_reviewed()
    {
        var import = await ImportedAsync(Source(Item("a", key: "WEB-1")));
        (await WithImportsAsync(s => s.FinishAsync(import, Ct))).Error.ShouldBeNull();
        await WithDbAsync(async db =>
        {
            var issue = await db.Issues.SingleAsync(Ct);
            var meeting = new MeetingSession
            {
                Id = Guid.CreateVersion7(),
                WorkspaceId = _workspace.Id,
                ProjectId = issue.ProjectId,
                Language = "en",
                StartedById = _owner,
                AgentId = _owner,
                StartedAt = DateTimeOffset.UtcNow,
            };
            db.Meetings.Add(meeting);
            db.MeetingProposals.Add(new MeetingProposal
            {
                Id = Guid.CreateVersion7(),
                WorkspaceId = _workspace.Id,
                SessionId = meeting.Id,
                IssueId = issue.Id,
                Operation = ProposalOperation.Comment,
                Value = "Heard",
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
        });

        var refused = await WithImportsAsync(s => s.UndoAsync(import, Ct));

        refused.Value!.Undone.ShouldBeFalse();
        refused.Value.Check.Blockers.Select(b => (b.Kind, b.IssueKey)).ShouldBe([("proposal", "WEB-1")]);

        await WithDbAsync(async db => await db.MeetingProposals.ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, ProposalStatus.Rejected), Ct));
        (await WithImportsAsync(s => s.UndoAsync(import, Ct))).Value!.Undone.ShouldBeTrue();
    }

    [Fact]
    public async Task Undo_keeps_a_placeholder_someone_merged_history_into()
    {
        var source = Source(Item("a", key: "WEB-1", assignee: "u1"));
        source.Records.Insert(0, new SourcePerson { Id = "u1", Name = "Sofie Larsen" });
        var import = await ImportedAsync(source);
        await ReadAsync<ProjectResponse>(await _client.PostAsJsonAsync(Url("projects"), new CreateProjectRequest("OWN", "Ours"), Json.Options, Ct), HttpStatusCode.Created);
        var placeholder = (await GetAsync<List<MemberResponse>>(_client, Url("members"))).Single(m => m.Status == MemberStatus.Placeholder);
        (await _client.PostAsJsonAsync(Url("issues"), new CreateIssueRequest("OWN", "Theirs", Assignee: placeholder.Id.ToString()), Json.Options, Ct)).EnsureSuccessStatusCode();

        (await WithImportsAsync(s => s.UndoAsync(import, Ct))).Value!.Undone.ShouldBeTrue();

        await WithDbAsync(async db => (await db.Members.CountAsync(m => m.Id == placeholder.Id, Ct)).ShouldBe(1));
    }

    [Fact]
    public async Task What_a_failed_run_had_created_can_be_undone_and_then_the_import_deleted()
    {
        var import = await ImportedAsync(Source(Item("a", key: "WEB-1")));
        await WithDbAsync(async db => await db.ImportRuns.ExecuteUpdateAsync(s => s.SetProperty(r => r.State, ImportRunState.Failed), Ct));

        var failed = (await WithImportsAsync(s => s.GetAsync(import, Ct))).Value!;
        (failed.Committed, failed.Deletable).ShouldBe((false, false));
        (await WithImportsAsync(s => s.DeleteAsync(import, Ct)))!.Code.ShouldBe("import_has_records");

        (await WithImportsAsync(s => s.UndoAsync(import, Ct))).Value!.Undone.ShouldBeTrue();
        (await WithImportsAsync(s => s.DeleteAsync(import, Ct))).ShouldBeNull();
        await WithDbAsync(async db =>
        {
            (await db.WorkspaceImports.CountAsync(Ct)).ShouldBe(0);
            (await db.ImportRuns.CountAsync(Ct)).ShouldBe(0);
        });
    }

    [Fact]
    public async Task An_import_whose_issues_were_all_deleted_is_deleted_without_an_undo()
    {
        await ReadAsync<ProjectResponse>(await _client.PostAsJsonAsync(Url("projects"), new CreateProjectRequest("OWN", "Ours"), Json.Options, Ct), HttpStatusCode.Created);
        var source = Source(Item("a", key: "WEB-1"));
        var import = await ImportedAsync(source, await MappingAsync(source) with { Projects = new Dictionary<string, ProjectTarget> { ["p"] = new("OWN", "Ours", Existing: true) } });
        (await WithImportsAsync(s => s.GetAsync(import, Ct))).Value!.Deletable.ShouldBeFalse();

        await DeleteIssueAsync((await KeysAsync()).Single());

        await WithDbAsync(async db => (await db.ImportedItems.CountAsync(i => i.EntityKind == ImportedEntityKind.Issue, Ct)).ShouldBe(1, "a re-run needs the row"));
        (await WithImportsAsync(s => s.GetAsync(import, Ct))).Value!.Deletable.ShouldBeTrue();
        (await WithImportsAsync(s => s.DeleteAsync(import, Ct))).ShouldBeNull();
    }

    [Fact]
    public async Task An_import_waiting_to_write_its_issues_is_not_deleted()
    {
        var source = Source(Item("a", key: "WEB-1"));
        var import = await AddImportAsync(source, await MappingAsync(source));
        await AddRunAsync(import, ImportRunState.Running);

        (await WithImportsAsync(s => s.DeleteAsync(import, Ct)))!.Code.ShouldBe("import_busy");
    }

    [Fact]
    public async Task Deleting_an_import_stops_the_dry_run_that_reads_its_source()
    {
        var source = Source(Item("a", key: "WEB-1"));
        var slow = new Endless(source);
        Serve(slow);
        var import = await ConnectedAsync(source);
        await QueueAsync(import, ImportRunKind.DryRun);
        await slow.Reading.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        (await WithImportsAsync(s => s.DeleteAsync(import, Ct))).ShouldBeNull();

        await slow.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // The workspace's queue is free again, and the stopped run left no file behind.
        (await CommitAsync(Source(Item("b", key: "WEB-1")))).State.ShouldBe(ImportRunState.Succeeded);
        (await Factory.Services.GetRequiredService<ObjectStorage>().ListAsync($"{_workspace.Id}/imports/{import}", Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_file_uploaded_while_its_import_is_deleted_is_not_kept()
    {
        var import = (await WithImportsAsync(s => s.CreateAsync(new CreateImportRequest(SourceKinds.Csv), Ct))).Value!.Id;
        var files = Factory.Services.GetRequiredService<ObjectStorage>();
        var prefix = $"{_workspace.Id}/imports/{import}";
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "Title\nFirst", Ct);
            await WithDbAsync(async db =>
            {
                Task<IssueResult<CsvPreview>> upload = null!;
                await DeletingAsync(db, import, async () =>
                {
                    upload = WithImportsAsync(s => s.StoreCsvAsync(import, path, Ct));
                    while ((await files.ListAsync(prefix, Ct)).Count == 0)
                    {
                        await Task.Delay(50, Ct);
                    }
                });
                (await upload).Error!.Code.ShouldBe("import_not_found");
            });
        }
        finally
        {
            File.Delete(path);
        }

        (await files.ListAsync(prefix, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_import_deleted_while_its_run_is_queued_is_gone_and_auto_sync_still_queues_the_others()
    {
        var source = Source(Item("a", key: "WEB-1"));
        Serve(source);
        var (queued, synced, other) = (await ConnectedAsync(source), await ConnectedAsync(source), await ConnectedAsync(source));
        foreach (var import in new[] { synced, other })
        {
            (await WithImportsAsync(s => s.SetAutoSyncAsync(import, true, Ct))).Error.ShouldBeNull();
        }

        await WithDbAsync(async db =>
        {
            Task<IssueResult<ImportRun>> queue = null!;
            await DeletingAsync(db, queued, async () =>
            {
                queue = WithImportsAsync(s => s.QueueAsync(queued, ImportRunKind.DryRun, Ct));
                await Task.Delay(500, Ct); // Long enough to be waiting on the deleted row; if it isn't, the answer is the same.
            });
            (await queue).Error!.Code.ShouldBe("import_not_found");

            Task<bool> sync = null!;
            await DeletingAsync(db, synced, async () =>
            {
                sync = SyncAsync(other, new Outbox(), DateTimeOffset.UtcNow.AddHours(2));
                await Task.Delay(500, Ct);
            });
            (await sync).ShouldBeTrue();
        });
        (await WaitForAsync(await LatestRunAsync(other))).State.ShouldBe(ImportRunState.Succeeded);
    }

    /// <summary>Deletes the import, and commits that only after <paramref name="meanwhile"/>: what runs there still sees it.</summary>
    private static async Task DeletingAsync(KuproDbContext db, Guid import, Func<Task> meanwhile) =>
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(Ct);
            await db.WorkspaceImports.Where(i => i.Id == import).ExecuteDeleteAsync(Ct);
            await meanwhile();
            await tx.CommitAsync(Ct);
        });

    /// <summary>A source that never finishes reading until it is told to stop.</summary>
    private sealed class Endless(FakeConnector source) : ISourceConnector
    {
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<SourceDescription> DescribeAsync(CancellationToken ct) => source.DescribeAsync(ct);

        public async IAsyncEnumerable<ISnapshotRecord> ReadAsync(ReadScope scope, string? cursor, [EnumeratorCancellation] CancellationToken ct)
        {
            yield return source.Records[0];
            Reading.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            finally
            {
                Stopped.TrySetResult();
            }
        }

        public Task<Stream> FetchAttachmentAsync(SourceAttachment attachment, CancellationToken ct) => source.FetchAttachmentAsync(attachment, ct);
    }

    [Fact]
    public async Task Finish_deletes_the_token_and_ends_the_import_but_keeps_its_aliases()
    {
        var import = await ImportedAsync(Source(Item("a", key: "4567")));
        await WithDbAsync(async db =>
        {
            await db.WorkspaceImports.Where(i => i.Id == import).ExecuteUpdateAsync(s => s.SetProperty(i => i.EncryptedToken, "secret").SetProperty(i => i.AutoSync, true), Ct);
        });

        var finished = await WithImportsAsync(s => s.FinishAsync(import, Ct));

        finished.Error.ShouldBeNull();
        await WithDbAsync(async db =>
        {
            var row = await db.WorkspaceImports.SingleAsync(i => i.Id == import, Ct);
            (row.State, row.EncryptedToken, row.AutoSync).ShouldBe((ImportState.Finished, (string?)null, false));
            (await db.IssueAliases.CountAsync(Ct)).ShouldBe(1);
        });
        (await WithImportsAsync(s => s.FinishAsync(import, Ct))).Error!.Code.ShouldBe("import_closed");
    }

    [Fact]
    public async Task A_finished_import_can_be_undone_deleted_and_imported_again()
    {
        var source = Source(Item("a", key: "WEB-1"));
        var import = await ImportedAsync(source);
        (await WithImportsAsync(s => s.FinishAsync(import, Ct))).Error.ShouldBeNull();
        await EditAsync("WEB-1", new UpdateIssueRequest(Title: "Edited after the finish"));
        (await WithImportsAsync(s => s.DeleteAsync(import, Ct)))!.Code.ShouldBe("import_has_records");
        (await WithImportsAsync(s => s.CheckUndoAsync(import, Ct))).Value!.Edited.ShouldBe(["WEB-1"]);

        (await WithImportsAsync(s => s.UndoAsync(import, Ct))).Value!.Undone.ShouldBeTrue();

        await WithDbAsync(async db =>
        {
            (await db.Issues.CountAsync(Ct)).ShouldBe(0);
            (await db.Projects.CountAsync(Ct)).ShouldBe(0);
        });
        (await WithImportsAsync(s => s.UndoAsync(import, Ct))).Error!.Code.ShouldBe("import_closed");
        (await WithImportsAsync(s => s.DeleteAsync(import, Ct))).ShouldBeNull();
        (await CommitAsync(source)).State.ShouldBe(ImportRunState.Succeeded);
        (await IssueAsync("WEB-1")).Title.ShouldBe("Item a");
    }

    [Fact]
    public async Task People_marked_invite_are_invited_once_the_run_brought_their_history()
    {
        var source = Source(Item("a", key: "WEB-1", assignee: "u1"), Item("b", key: "WEB-2", assignee: "u2"));
        source.Records.InsertRange(0, [new SourcePerson { Id = "u1", Name = "Sofie Larsen", Email = "sofie@acme.example" }, new SourcePerson { Id = "u2", Name = "No Mail" }]);
        var mapping = await MappingAsync(source) with
        {
            People = new Dictionary<string, PersonTarget> { ["u1"] = new(PersonAction.Invite), ["u2"] = new(PersonAction.Invite) },
        };

        var run = await CommitAsync(source, mapping);

        (Counts(run).Invited, Counts(run).NotInvited).ShouldBe((1, 1));
        var members = await GetAsync<List<MemberResponse>>(_client, Url("members"));
        var sofie = members.Single(m => m.Name == "Sofie Larsen");
        sofie.Status.ShouldBe(MemberStatus.Invited);
        (await IssueAsync("WEB-1")).Assignee!.Id.ShouldBe(sofie.Id);
        members.Single(m => m.Name == "No Mail").Status.ShouldBe(MemberStatus.Placeholder);
    }

    [Fact]
    public async Task The_import_lists_the_people_it_brought_in_and_how()
    {
        var source = Source(Item("a", key: "WEB-1", assignee: "u1"), Item("b", key: "WEB-2", assignee: "u2"), Item("c", key: "WEB-3", assignee: "u3"));
        source.Records.InsertRange(0, [
            new SourcePerson { Id = "u1", Name = "Owner Here" },
            new SourcePerson { Id = "u2", Name = "Sofie Larsen", Email = "sofie@acme.example" },
            new SourcePerson { Id = "u3", Name = "Gone Person" },
        ]);
        var mapping = await MappingAsync(source) with
        {
            People = new Dictionary<string, PersonTarget>
            {
                ["u1"] = new(PersonAction.Member, _owner),
                ["u2"] = new(PersonAction.Invite),
                ["u3"] = new(PersonAction.Placeholder),
            },
        };

        var run = await CommitAsync(source, mapping);

        (Counts(run).Matched, Counts(run).Members, Counts(run).Invited).ShouldBe((1, 2, 1));
        var import = await GetAsync<ImportResponse>(_client, Url($"imports/{run.ImportId}"));
        var members = await GetAsync<List<MemberResponse>>(_client, Url("members"));
        import.People!.Select(p => (p.SourceId, p.Outcome)).ShouldBe([
            ("u1", ImportPersonOutcome.Matched), ("u2", ImportPersonOutcome.Invited), ("u3", ImportPersonOutcome.Placeholder),
        ]);
        import.People!.Single(p => p.SourceId == "u1").MemberId.ShouldBe(_owner);
        import.People!.Single(p => p.SourceId == "u2").MemberId.ShouldBe(members.Single(m => m.Name == "Sofie Larsen").Id);
        (await GetAsync<List<ImportResponse>>(_client, Url("imports"))).Single().People.ShouldBeNull("only getImport carries the people");
    }

    [Fact]
    public async Task A_token_unused_for_ninety_days_is_deleted()
    {
        var stale = await ImportedAsync(Source(Item("a", key: "WEB-1")));
        var fresh = await AddImportAsync(Source(Item("b", key: "OTH-1")), await MappingAsync(Source(Item("b", key: "OTH-1"))));
        var now = DateTimeOffset.UtcNow;
        await WithDbAsync(async db =>
        {
            await db.WorkspaceImports.Where(i => i.Id == stale).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.EncryptedToken, "old").SetProperty(i => i.AutoSync, true).SetProperty(i => i.LastRunAt, now - ImportJob.TokenKeptFor - TimeSpan.FromDays(1)), Ct);
            await db.WorkspaceImports.Where(i => i.Id == fresh).ExecuteUpdateAsync(s => s.SetProperty(i => i.EncryptedToken, "new"), Ct);

            (await ImportJob.PurgeTokensAsync(db, now, Ct)).ShouldBe(1);

            var rows = await db.WorkspaceImports.AsNoTracking().ToDictionaryAsync(i => i.Id, Ct);
            (rows[stale].EncryptedToken, rows[stale].AutoSync).ShouldBe(((string?)null, false));
            rows[fresh].EncryptedToken.ShouldBe("new");
        });
    }

    [Theory]
    [InlineData("da-DK", ImportRunState.Succeeded, "Importen fra Jira til Acme er færdig", "12 opgaver")]
    [InlineData("en", ImportRunState.Succeeded, "Your import from Jira into Acme is done", "12 issues")]
    [InlineData("da", ImportRunState.Failed, "Importen fra Jira til Acme stoppede", "Token rejected.")]
    [InlineData("en-GB", ImportRunState.Failed, "Your import from Jira into Acme stopped", "Run the import again")]
    public void The_owner_hears_in_their_language(string locale, ImportRunState state, string subject, string inBody)
    {
        var mail = ImportMail.For("owner@acme.example", locale, "Acme", "Jira", state, 12, "Token rejected.");

        mail.Subject.ShouldBe(subject);
        mail.Body.ShouldContain(inBody);
    }
}
