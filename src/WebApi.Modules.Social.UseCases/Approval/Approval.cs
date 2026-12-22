using System.Text.Json;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Contracts.Runs;
using soft.square.net.WebApi.Contracts.Workflows;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Approval;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Approval;

/// <summary>What the module declares to the workflow engine: one record type, one start event, two actions.</summary>
public static class ApprovalWorkflows
{
    public const string Domain = "social";
    public const string Module = "social";
    public const string RecordType = "post";
    public const string Submitted = "submitted";
    public const string Approve = "approve";
    public const string Reject = "reject";
    public const string Approved = "approved";
    public const string Rejected = "rejected";

    // Routes under /api/social. Every version has its own path.
    public const string ConfirmSubmittedPath = "workflow/posts/{id}/confirm-submitted";
    public const string ApprovePath = "workflow/posts/{id}/approve";
    public const string RejectPath = "workflow/posts/{id}/reject";
    public const string ApproveApproversPath = "workflow/posts/{id}/approve-approvers";
    public const string RejectApproversPath = "workflow/posts/{id}/reject-approvers";
}

/// <summary>Remembers workflow commands already carried out, and saves a changed post together with the command (one transaction).</summary>
public interface IAppliedCommandStore
{
    Task<AppliedCommand?> FindAsync(string commandId, CancellationToken ct);
    /// <summary>Saves the post (tracked, changed) and the command in one save.</summary>
    Task SaveAsync(SocialPost post, AppliedCommand command, CancellationToken ct);
}

/// <summary>Puts a post to approval: it waits as PendingApproval and the module announces the submission as a workflow notice (outbox, sent when the save commits).</summary>
public sealed class ApprovalSubmitter(IIntegrationEvents events)
{
    /// <summary>Call before the post is saved: the post and the notice are saved together.</summary>
    public void Submit(SocialPost post, string? by)
    {
        var occurrence = Guid.NewGuid().ToString("N");
        post.SubmitForApproval(occurrence, by);
        events.Publish(WorkflowSignal.TypeOf(ApprovalWorkflows.Module),
            new WorkflowSignal(ApprovalWorkflows.Submitted, 1, post.RecordRef, post.Area, occurrence), subject: $"post:{post.Id}");
    }
}

/// <summary>What the platform's workflow guards read of a post.</summary>
public sealed class PostWorkflowRecords(IRepository<SocialPost> posts, IAppliedCommandStore applied) : IWorkflowCommandRecords
{
    public async Task<WorkflowRecordState?> FindRecordAsync(RunRecordRef record, CancellationToken ct)
    {
        var post = await FindPostAsync(record.Id, ct);
        return post is null ? null : new WorkflowRecordState(post.ApprovalRunId, post.Area, post.Scopes);
    }

    public async Task<AppliedWorkflowCommand?> FindAppliedAsync(string commandId, CancellationToken ct)
    {
        var found = await applied.FindAsync(commandId, ct);
        return found is null ? null
            : new AppliedWorkflowCommand(found.RequestHash, JsonSerializer.Deserialize<WorkflowCommandResponse>(found.ResponseJson, IntegrationEnvelope.JsonOptions)!);
    }

    public async Task<SocialPost?> FindPostAsync(string id, CancellationToken ct) =>
        Guid.TryParse(id, out var guid) ? await posts.FirstOrDefaultAsync(new PostByIdSpec(guid), ct) : null;
}

/// <summary>
/// What the module does once the platform's guards accepted a workflow call: confirms the submission and its run, says who
/// may decide, and carries out the decision (approve or reject with a reason). The guards (caller, run, area, the person's
/// right) are the platform's; the rest here is the module's own: the post's state and version, and the author rule.
/// </summary>
public sealed class ApprovalWorkflow(PostWorkflowRecords records, IRepository<SocialPost> posts, IAppliedCommandStore store, AuditTrail audit,
    IOptions<SocialOptions> options, TimeProvider clock)
{
    /// <summary>The module's yes for a submission, or null (404): the post is not waiting for this occurrence.</summary>
    public async Task<WorkflowEventConfirmation?> ConfirmSubmittedAsync(WorkflowEventAccepted accepted, CancellationToken ct)
    {
        var post = await records.FindPostAsync(accepted.Record.Id, ct);
        if (post is null || post.BindRun(accepted.Request.Occurrence, accepted.Request.RunId) is not { } run) return null;
        await posts.UpdateAsync(post, ct);
        return new WorkflowEventConfirmation(run, post.RecordRef, post.Area, options.Value.Approval.Definition,
            JsonSerializer.SerializeToElement(new { version = post.Version }));
    }

    /// <summary>Who may decide: those who hold the decision permission in the story's unit, but not the person who submitted it (unless the rule lets them). Null: no unit, no approver can be found.</summary>
    public async Task<WorkflowApproversResponse?> ApproversAsync(WorkflowApproversAccepted accepted, CancellationToken ct)
    {
        var post = await records.FindPostAsync(accepted.Record.Id, ct);
        if (post is null || post.Scopes.Count == 0 || post.State != SocialPostState.PendingApproval) return null;
        var excluded = !post.AuthorMayApprove && post.SubmittedBy is { Length: > 0 } author ? new[] { author } : [];
        return accepted.Answer([[.. post.Scopes]], excluded: excluded);
    }

    /// <summary>Carries out approve or reject; exactly one of the two results is set.</summary>
    public async Task<(WorkflowCommandResponse? Response, WorkflowRefusal? Refusal)> ApplyAsync(WorkflowCommandAccepted accepted, CancellationToken ct)
    {
        var command = accepted.Command;
        var post = await records.FindPostAsync(accepted.Record.Id, ct);
        if (post is null) return (null, new WorkflowRefusal(403, WorkflowRefusal.Record, "This run may not change that record."));
        // The answer applies only to the version the question was asked about.
        if (command.ExpectedVersion != post.Version)
            return (null, new WorkflowRefusal(409, "workflow-version", $"The post changed: it is at version {post.Version}, the command expects {command.ExpectedVersion}."));
        if (post.State != SocialPostState.PendingApproval)
            return (null, new WorkflowRefusal(409, "workflow-state", "The post is not waiting for approval."));
        var userId = command.Decision!.UserId;
        if (!post.AuthorMayApprove && string.Equals(userId, post.SubmittedBy, StringComparison.Ordinal))
            return (null, new WorkflowRefusal(403, WorkflowRefusal.Decision, "The person who submitted the post may not decide it."));

        var now = clock.GetUtcNow();
        string outcome, action;
        switch (accepted.Action.Key)
        {
            case ApprovalWorkflows.Approve:
                post.Approve(userId, now);
                (outcome, action) = (ApprovalWorkflows.Approved, AuditActions.PostApproved);
                break;
            case ApprovalWorkflows.Reject:
                var reason = command.Input is { ValueKind: JsonValueKind.Object } input && input.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String
                    ? r.GetString() : null;
                // The engine refuses a rejection with nothing typed before it sends it; a command that still arrives without a usable reason gets the fixed text.
                post.Reject(userId, RejectionReasons.Clean(reason), now);
                (outcome, action) = (ApprovalWorkflows.Rejected, AuditActions.PostRejected);
                break;
            default:
                return (null, new WorkflowRefusal(400, WorkflowRefusal.Invalid, "Unknown action."));
        }

        var response = new WorkflowCommandResponse(outcome, post.Version);
        await store.SaveAsync(post, AppliedCommand.Of(command.CommandId, accepted.RequestHash,
            JsonSerializer.Serialize(response, IntegrationEnvelope.JsonOptions), now), ct);
        // The audit names the person who decided; the entry's own user is the workflow identity that carried it out.
        await audit.RecordAsync(action, post.AccountId, post.Id, $"{post.Network}: story {post.StoryId} by {userId}", ct);
        return (response, null);
    }
}

/// <summary>Submit a draft for approval by hand (a rule that requires approval does it by itself when it makes the draft).</summary>
public sealed record SubmitPostCommand(Guid Id) : ICommand<Result<PostDto>>;

public sealed class SubmitPostHandler(DraftGuard guard, ApprovalSubmitter submitter, IRepository<SocialPost> posts, AuditTrail audit)
    : ICommandHandler<SubmitPostCommand, Result<PostDto>>
{
    public async ValueTask<Result<PostDto>> Handle(SubmitPostCommand command, CancellationToken ct)
    {
        var loaded = await guard.LoadAsync(command.Id, forSending: false, ct);
        if (!loaded.IsSuccess) return loaded.As<PostDto>();
        var (post, account, _, me) = loaded.Value;
        if (!post.RequiresApproval) return Result<PostDto>.Conflict("This post needs no approval.");
        if (post.Sendable) return Result<PostDto>.Conflict("This text is already approved.");
        if (post.State is not (SocialPostState.Draft or SocialPostState.Failed or SocialPostState.Cancelled))
            return Result<PostDto>.Conflict("Only a draft can be submitted for approval.");
        if (post.UnpublishedAt is not null) return Result<PostDto>.Conflict("The story was taken down after this post was made, so it cannot be submitted.");
        if (post.Scopes.Count == 0) return Result<PostDto>.Conflict("The story has no unit, so no approver can be found for it.");

        submitter.Submit(post, me);
        await posts.UpdateAsync(post, ct);
        await audit.RecordAsync(AuditActions.PostSubmitted, account.Id, post.Id, $"{post.Network}: story {post.StoryId}", ct);
        return PostDto.From(post, account.DisplayName);
    }
}
