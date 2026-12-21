using soft.square.net.WebApi.Contracts.Workflows;
using soft.square.net.WebApi.Modules.Social.UseCases.Approval;

namespace soft.square.net.WebApi.Modules.Social.Web.Workflow;

/// <summary>
/// The routes the workflow engine calls (POST, as its service identity, never a person): confirm that a post was submitted,
/// say who may decide, and carry out the decision. The platform's guards check the caller, the run, the area and the
/// person's right first; the module's own checks follow (<see cref="ApprovalWorkflow"/>). They are left out of the OpenAPI
/// description and the client: no page calls them.
/// </summary>
public static class WorkflowRoutes
{
    private static readonly soft.square.net.WebApi.Contracts.ModuleManifest Manifest = new SocialModule().Manifest;

    public static RouteHandlerBuilder MapConfirmSubmitted(IEndpointRouteBuilder app) =>
        app.MapPost("/{id:guid}/confirm-submitted", async (Guid id, WorkflowEventConfirmRequest request, WorkflowEventGuard guard,
                PostWorkflowRecords records, ApprovalWorkflow workflow, CancellationToken ct) =>
            {
                var check = await guard.CheckAsync(Manifest, new WorkflowEventCall(ApprovalWorkflows.Submitted, 1, id.ToString(), request), records, ct);
                if (check.Refusal is { } refusal) return refusal.ToResult();
                return await workflow.ConfirmSubmittedAsync(check.Accepted!, ct) is { } confirmation
                    ? Results.Ok(confirmation) : WorkflowRefusal.NotConfirmed.ToResult();
            })
            .RequirePermission(SocialPermissions.WorkflowCommand).WithName("Social_WorkflowConfirmSubmitted").ExcludeFromDescription();

    public static RouteHandlerBuilder MapApprovers(IEndpointRouteBuilder app, string path, string action) =>
        app.MapPost(path, async (Guid id, WorkflowApproversRequest request, WorkflowApproversGuard guard, PostWorkflowRecords records,
                ApprovalWorkflow workflow, CancellationToken ct) =>
            {
                var check = await guard.CheckAsync(Manifest, new WorkflowApproversCall(action, 1, id.ToString(), request), records, ct);
                if (check.Refusal is { } refusal) return refusal.ToResult();
                return await workflow.ApproversAsync(check.Accepted!, ct) is { } answer
                    ? Results.Ok(answer)
                    : Results.Problem("No one can be found to approve this post (it has no unit, or is not waiting).", statusCode: 409);
            })
            .RequirePermission(SocialPermissions.WorkflowCommand).WithName("Social_WorkflowApprovers_" + action).ExcludeFromDescription();

    public static RouteHandlerBuilder MapCommand(IEndpointRouteBuilder app, string path, string action) =>
        app.MapPost(path, async (Guid id, WorkflowCommandEnvelope command, WorkflowCommandGuard guard, PostWorkflowRecords records,
                ApprovalWorkflow workflow, CancellationToken ct) =>
            {
                var check = await guard.CheckAsync(Manifest, new WorkflowCommandCall(action, 1, id.ToString(), command), records, ct);
                if (check.Refusal is { } refusal) return refusal.ToResult();
                if (check.Replay is { } replay) return Results.Ok(replay);
                var (response, failed) = await workflow.ApplyAsync(check.Accepted!, ct);
                return failed is not null ? failed.ToResult() : Results.Ok(response);
            })
            .RequirePermission(SocialPermissions.WorkflowCommand).WithName("Social_WorkflowCommand_" + action).ExcludeFromDescription();
}
