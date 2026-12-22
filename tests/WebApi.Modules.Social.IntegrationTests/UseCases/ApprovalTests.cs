using soft.square.net.Organization.Contracts;
using System.Text.Json;
using Ardalis.Result;
using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Contracts.Workflows;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Approval;
using soft.square.net.WebApi.Modules.Social.UseCases.Events;
using soft.square.net.WebApi.Modules.Social.UseCases.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases.Rules;

namespace soft.square.net.WebApi.Modules.Social.IntegrationTests.UseCases;

public class ApprovalTests : IDisposable
{
    private readonly Harness _h = new();
    private static readonly Guid Unit = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public void Dispose() => _h.Dispose();

    private StoryEventData Event(Guid? unit, int version = 1) => new("story1", version, "article", ["c1"], "/org/news/sports", ["ar", "en"], unit);

    private async Task<SocialPost> MadeByRuleAsync(bool approval = true, bool authorMayApprove = false, Guid? unit = null, bool withUnit = true)
    {
        await _h.SetMailboxAsync();
        var account = await _h.ConnectedTelegramAsync();
        var created = await _h.CreateRule().Handle(new CreateRuleCommand(new RuleInput("أخبار", account.Id, true, ["ar"], ["/org/news"], null, "{title}", approval, authorMayApprove)), default);
        Assert.True(created.IsSuccess);
        await _h.StoryEvents.PublishedAsync(Event(withUnit ? unit ?? Unit : null), default);
        return await _h.Context.Posts.SingleAsync();
    }

    private async Task<WorkflowEventConfirmation?> ConfirmAsync(SocialPost post, string occurrence, string run)
    {
        _h.AsEngine();
        var check = await _h.EventGuard.CheckAsync(_h.Manifest, new WorkflowEventCall("submitted", 1, post.Id.ToString(), new(occurrence, run, post.RecordRef, post.Area)), _h.Records);
        Assert.Null(check.Refusal);
        return await _h.Workflow.ConfirmSubmittedAsync(check.Accepted!, default);
    }

    private async Task<(WorkflowCommandResponse? Response, WorkflowRefusal? Refusal, bool Replayed)> DecideAsync(SocialPost post, string action, string commandId, string user = "approver-1",
        long? version = null, object? input = null, string? run = null)
    {
        _h.AsEngine();
        var envelope = new WorkflowCommandEnvelope(commandId, run ?? "wr-1", post.RecordRef, post.Area, version ?? post.Version, new WorkflowCommandDecision(user, "task-1"),
            input is null ? null : JsonSerializer.SerializeToElement(input));
        var check = await _h.CommandGuard.CheckAsync(_h.Manifest, new WorkflowCommandCall(action, 1, post.Id.ToString(), envelope), _h.Records);
        if (check.Refusal is { } refusal) return (null, refusal, false);
        if (check.Replay is { } replay) return (replay, null, true);
        var (response, failed) = await _h.Workflow.ApplyAsync(check.Accepted!, default);
        return (response, failed, false);
    }

    /// <summary>Submitted by a rule, the engine confirmed it with run wr-1.</summary>
    private async Task<SocialPost> PendingWithRunAsync(bool authorMayApprove = false)
    {
        var post = await MadeByRuleAsync(authorMayApprove: authorMayApprove);
        Assert.Equal(SocialPostState.PendingApproval, post.State);
        Assert.NotNull(await ConfirmAsync(post, post.ApprovalOccurrence!, "wr-1"));
        return post;
    }

    [Fact]
    public async Task A_rule_that_needs_approval_makes_a_pending_post_and_announces_it_to_the_workflow()
    {
        var post = await MadeByRuleAsync();

        Assert.Equal(SocialPostState.PendingApproval, post.State);
        Assert.True(post.RequiresApproval);
        Assert.False(post.Sendable);
        var notice = Assert.Single(_h.Events.Published);
        Assert.Equal("social.workflow-signal.v1", notice.Type);
        var signal = notice.DataAs<WorkflowSignal>();
        Assert.Equal(new WorkflowSignal("submitted", 1, $"social:post:{post.Id}", UnitScopes.Of(Unit), post.ApprovalOccurrence!), signal);
        Assert.Equal(0, _h.Telegram.Publishes);
    }

    [Fact]
    public async Task A_rule_that_needs_no_approval_makes_a_plain_draft_and_announces_nothing()
    {
        var post = await MadeByRuleAsync(approval: false);

        Assert.Equal(SocialPostState.Draft, post.State);
        Assert.True(post.Sendable);
        Assert.Empty(_h.Events.Published);
    }

    [Fact]
    public async Task A_story_without_a_unit_stays_a_draft_that_cannot_be_sent_or_submitted()
    {
        var post = await MadeByRuleAsync(withUnit: false);

        Assert.Equal(SocialPostState.Draft, post.State);
        Assert.Empty(_h.Events.Published);
        Assert.Equal(ResultStatus.Conflict, (await _h.SendPost().Handle(new SendPostCommand(post.Id), default)).Status);
        Assert.Equal(ResultStatus.Conflict, (await _h.SubmitPost().Handle(new SubmitPostCommand(post.Id), default)).Status);
    }

    [Fact]
    public async Task A_pending_post_cannot_be_sent_scheduled_or_edited_but_can_be_cancelled()
    {
        var post = await MadeByRuleAsync();

        Assert.Equal(ResultStatus.Conflict, (await _h.SendPost().Handle(new SendPostCommand(post.Id), default)).Status);
        Assert.Equal(ResultStatus.Conflict, (await _h.SchedulePost().Handle(new SchedulePostCommand(post.Id, _h.Clock.Now.AddHours(1)), default)).Status);
        Assert.Throws<soft.square.net.WebApi.SharedKernel.DomainException>(() => post.Edit("new text"));
        Assert.Equal(0, _h.Telegram.Publishes);

        var cancelled = await _h.CancelPost().Handle(new CancelPostCommand(post.Id), default);
        Assert.Equal("Cancelled", cancelled.Value.State);
    }

    [Fact]
    public async Task The_engine_confirms_a_submission_once_and_keeps_the_first_run()
    {
        var post = await MadeByRuleAsync();

        var first = await ConfirmAsync(post, post.ApprovalOccurrence!, "wr-1");
        var again = await ConfirmAsync(post, post.ApprovalOccurrence!, "wr-other");

        Assert.Equal("wr-1", first!.RunId);
        Assert.Equal("wr-1", again!.RunId);
        Assert.Equal("social-post-approval", first.Definition);
        Assert.Equal(post.RecordRef, first.Record);
        Assert.Equal(post.Version, first.Payload!.Value.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task An_occurrence_the_module_did_not_raise_is_not_confirmed()
    {
        var post = await MadeByRuleAsync();
        Assert.Null(await ConfirmAsync(post, "someone-elses-occurrence", "wr-1"));
        Assert.Null(post.ApprovalRunId);
    }

    [Fact]
    public async Task Someone_who_is_not_the_workflow_identity_cannot_confirm_or_decide()
    {
        var post = await PendingWithRunAsync();
        _h.SignInAs("user-1");

        var event_ = await _h.EventGuard.CheckAsync(_h.Manifest, new WorkflowEventCall("submitted", 1, post.Id.ToString(), new(post.ApprovalOccurrence!, "wr-1", post.RecordRef, post.Area)), _h.Records);
        Assert.Equal(WorkflowRefusal.Caller, event_.Refusal!.Code);

        _h.SignInAs("user-1");
        var envelope = new WorkflowCommandEnvelope("c-1", "wr-1", post.RecordRef, post.Area, post.Version, new WorkflowCommandDecision("approver-1", "t"));
        var command = await _h.CommandGuard.CheckAsync(_h.Manifest, new WorkflowCommandCall("approve", 1, post.Id.ToString(), envelope), _h.Records);
        Assert.Equal(WorkflowRefusal.Caller, command.Refusal!.Code);
    }

    [Fact]
    public async Task The_approvers_are_those_in_the_stories_unit_except_the_person_who_submitted_it()
    {
        var post = await MadeByRuleAsync(withUnit: true, unit: Unit);
        await ConfirmAsync(post, post.ApprovalOccurrence!, "wr-1");
        // A person (not a rule) submitted it: they may not approve their own submission.
        typeof(SocialPost).GetProperty(nameof(SocialPost.SubmittedBy))!.SetValue(post, "editor-1");

        _h.AsEngine();
        var check = await _h.ApproversGuard.CheckAsync(_h.Manifest, new WorkflowApproversCall("approve", 1, post.Id.ToString(), new("wr-1", post.RecordRef, post.Area)), _h.Records);
        var answer = await _h.Workflow.ApproversAsync(check.Accepted!, default);

        Assert.Equal([[UnitScopes.Of(Unit)]], answer!.Levels.Select(l => l.ToArray()));
        Assert.Equal(["editor-1"], answer.Excluded);
    }

    [Fact]
    public async Task Approving_makes_the_post_sendable_and_it_posts_once()
    {
        var post = await PendingWithRunAsync();

        var (response, refusal, replayed) = await DecideAsync(post, "approve", "cmd-1");

        Assert.Null(refusal);
        Assert.False(replayed);
        Assert.Equal("approved", response!.Outcome);
        Assert.Equal(SocialPostState.Approved, post.State);
        Assert.Equal("approver-1", post.ApprovedBy);
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == "post.approved" && a.Detail!.Contains("approver-1"));

        var sent = await _h.SendPost().Handle(new SendPostCommand(post.Id), default);
        Assert.Equal("Posted", sent.Value.State);
        Assert.Equal(1, _h.Telegram.Publishes);
    }

    [Fact]
    public async Task An_approved_post_can_be_scheduled_and_the_scheduler_sends_it()
    {
        var post = await PendingWithRunAsync();
        await DecideAsync(post, "approve", "cmd-1");
        _h.SignInAs("user-1");

        var scheduled = await _h.SchedulePost().Handle(new SchedulePostCommand(post.Id, _h.Clock.Now.AddMinutes(5)), default);
        _h.Clock.Advance(TimeSpan.FromMinutes(6));
        var sent = await _h.Runner.RunDueAsync("a", default);

        Assert.Equal("Scheduled", scheduled.Value.State);
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task Sending_the_same_command_again_changes_nothing_and_gets_the_same_answer()
    {
        var post = await PendingWithRunAsync();
        var asked = post.Version;
        var first = await DecideAsync(post, "approve", "cmd-1", version: asked);
        var after = post.Version;

        var same = await DecideAsync(post, "approve", "cmd-1", version: asked);
        var other = await DecideAsync(post, "approve", "cmd-1", version: asked, user: "approver-2"); // same id, another decision

        Assert.True(same.Replayed);
        Assert.Equal(first.Response, same.Response! with { Replayed = false });
        Assert.Equal(after, post.Version);
        Assert.Equal(WorkflowRefusal.CommandIdReused, other.Refusal!.Code);
        Assert.Equal(1, await _h.Context.AppliedCommands.CountAsync());
    }

    [Fact]
    public async Task Rejecting_sends_the_post_back_to_a_draft_with_the_reason_and_it_can_be_submitted_again()
    {
        var post = await PendingWithRunAsync();

        var (response, refusal, _) = await DecideAsync(post, "reject", "cmd-2", input: new { reason = "العنوان مضلل" });

        Assert.Null(refusal);
        Assert.Equal("rejected", response!.Outcome);
        Assert.Equal(SocialPostState.Draft, post.State);
        Assert.Equal("العنوان مضلل", post.RejectionReason);
        Assert.Equal("approver-1", post.RejectedBy);
        Assert.Null(post.ApprovalRunId);
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == "post.rejected");
        Assert.Equal(ResultStatus.Conflict, (await _h.SendPost().Handle(new SendPostCommand(post.Id), default)).Status);

        _h.SignInAs("user-1");
        var again = await _h.SubmitPost().Handle(new SubmitPostCommand(post.Id), default);
        Assert.Equal("PendingApproval", again.Value.State);
        Assert.Equal(2, _h.Events.Published.Count);
        Assert.Null(post.RejectionReason);
        Assert.Equal("user-1", post.SubmittedBy);
    }

    [Fact]
    public async Task A_rejection_with_no_reason_or_one_outside_the_declared_limits_is_refused_by_the_input_check()
    {
        var post = await PendingWithRunAsync();

        var none = await DecideAsync(post, "reject", "cmd-3");
        var blank = await DecideAsync(post, "reject", "cmd-4", input: new { reason = "" });
        var long_ = await DecideAsync(post, "reject", "cmd-5", input: new { reason = new string('س', SocialPost.ReasonLength + 1) });
        var spaces = await DecideAsync(post, "reject", "cmd-6", input: new { reason = "  \n  " });

        Assert.All(new[] { none, blank, long_, spaces }, r => Assert.Equal(400, r.Refusal!.Status));
        Assert.Equal(SocialPostState.PendingApproval, post.State);
    }

    [Fact]
    public async Task The_typed_reason_is_trimmed_and_kept_as_text_and_the_queue_gets_it_unchanged()
    {
        var post = await PendingWithRunAsync();

        var (_, refusal, _) = await DecideAsync(post, "reject", "cmd-7", input: new { reason = "  <b>العنوان</b> مضلل\u0007 " });

        Assert.Null(refusal);
        Assert.Equal("<b>العنوان</b> مضلل", post.RejectionReason); // text as typed: the pages encode it when they show it
        Assert.Equal(post.RejectionReason, PostDto.From(post).RejectionReason);
    }

    [Fact]
    public async Task A_person_without_the_approval_permission_cannot_decide()
    {
        var post = await PendingWithRunAsync();

        var (_, refusal, _) = await DecideAsync(post, "approve", "cmd-5", user: "nobody");

        Assert.Equal(WorkflowRefusal.Decision, refusal!.Code);
        Assert.Equal(SocialPostState.PendingApproval, post.State);
    }

    [Fact]
    public async Task The_person_who_submitted_cannot_approve_unless_the_rule_says_so()
    {
        var post = await PendingWithRunAsync();
        typeof(SocialPost).GetProperty(nameof(SocialPost.SubmittedBy))!.SetValue(post, "approver-1");
        var refused = await DecideAsync(post, "approve", "cmd-6", user: "approver-1");
        Assert.Equal(WorkflowRefusal.Decision, refused.Refusal!.Code);
        Assert.Equal(403, refused.Refusal.Status);

        var other = await DecideAsync(post, "approve", "cmd-7", user: "approver-2");
        Assert.Null(other.Refusal);
    }

    [Fact]
    public async Task The_author_may_approve_when_the_rule_allows_it()
    {
        var post = await PendingWithRunAsync(authorMayApprove: true);
        typeof(SocialPost).GetProperty(nameof(SocialPost.SubmittedBy))!.SetValue(post, "approver-1");

        var (_, refusal, _) = await DecideAsync(post, "approve", "cmd-8", user: "approver-1");

        Assert.Null(refusal);
        Assert.Equal(SocialPostState.Approved, post.State);
    }

    [Fact]
    public async Task An_answer_for_an_older_version_is_refused_and_a_decided_post_cannot_be_decided_again()
    {
        var post = await PendingWithRunAsync();

        var old = await DecideAsync(post, "approve", "cmd-9", version: post.Version - 1);
        Assert.Equal(409, old.Refusal!.Status);
        Assert.Equal(SocialPostState.PendingApproval, post.State);

        await DecideAsync(post, "approve", "cmd-10");
        var twice = await DecideAsync(post, "reject", "cmd-11", input: new { reason = "late" });
        Assert.NotNull(twice.Refusal); // the record no longer has that run
        Assert.Equal(SocialPostState.Approved, post.State);
    }

    [Fact]
    public async Task Changing_the_text_of_an_approved_post_takes_the_approval_back()
    {
        var post = await PendingWithRunAsync();
        await DecideAsync(post, "approve", "cmd-12");

        post.Edit("نص آخر");

        Assert.Equal(SocialPostState.Draft, post.State);
        Assert.False(post.Sendable);
        _h.SignInAs("user-1");
        Assert.Equal(ResultStatus.Conflict, (await _h.SendPost().Handle(new SendPostCommand(post.Id), default)).Status);
    }

    [Fact]
    public async Task Unpublish_while_waiting_flags_the_post_and_an_approval_then_cannot_send_it()
    {
        var post = await PendingWithRunAsync();

        await _h.StoryEvents.ChangedAsync(StoryEventKinds.Unpublished, Event(Unit, 2), default);

        Assert.Equal(SocialPostState.PendingApproval, post.State);
        Assert.NotNull(post.UnpublishedAt);
        await DecideAsync(post, "approve", "cmd-13");
        _h.SignInAs("user-1");
        var send = await _h.SendPost().Handle(new SendPostCommand(post.Id), default);
        Assert.Equal(ResultStatus.Conflict, send.Status);
        Assert.Equal(0, _h.Telegram.Publishes);
    }

    [Fact]
    public async Task An_update_while_waiting_flags_the_post_to_be_checked()
    {
        var post = await PendingWithRunAsync();

        await _h.StoryEvents.ChangedAsync(StoryEventKinds.Updated, Event(Unit, 2), default);

        Assert.NotNull(post.StoryChangedAt);
        Assert.Equal(SocialPostState.PendingApproval, post.State);
    }

    [Fact]
    public async Task A_person_can_submit_a_draft_by_hand_but_only_a_poster_may()
    {
        var post = await MadeByRuleAsync(withUnit: true);
        await _h.CancelPost().Handle(new CancelPostCommand(post.Id), default); // out of pending, as a cancelled post
        _h.SignInAs("stranger");
        var account = await _h.Context.Accounts.SingleAsync();
        account.SetPosters(["user-1"]);
        await _h.Context.SaveChangesAsync();

        Assert.Equal(ResultStatus.Forbidden, (await _h.SubmitPost().Handle(new SubmitPostCommand(post.Id), default)).Status);
        _h.SignInAs("user-1");
        var submitted = await _h.SubmitPost().Handle(new SubmitPostCommand(post.Id), default);
        Assert.Equal("PendingApproval", submitted.Value.State);
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == "post.submitted");
    }

    [Fact]
    public async Task The_manifest_declares_the_approval_workflow_with_declared_permissions()
    {
        var workflows = _h.Manifest.Workflows!;
        var declared = _h.Manifest.Permissions.Select(p => p.Name).ToList();

        Assert.Equal("social", workflows.Domain.Key);
        Assert.Contains(workflows.CommandPermission, declared);
        Assert.All(workflows.Actions, a => Assert.Contains(a.DecisionPermission!, declared));
        Assert.All(workflows.Actions, a => Assert.True(a.DecisionRequired && a.ApproversPath is not null));
        Assert.Equal(["approve", "reject"], workflows.Actions.Select(a => a.Key));
        Assert.Equal("submitted", Assert.Single(workflows.Events).Key);
        Assert.Contains("en", workflows.Domain.Titles.Keys);
        Assert.Contains("ar", workflows.Domain.Titles.Keys);
    }
}
