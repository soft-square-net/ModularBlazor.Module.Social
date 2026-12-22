using System.Text.Json;
using soft.square.net.WebApi.Contracts.Workflows;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Approval;

namespace soft.square.net.WebApi.Modules.Social.Web.Workflow;

/// <summary>
/// What the module declares to the workflow engine (<see cref="ModuleWorkflows"/>): the domain <c>social</c>, one record type
/// (<c>post</c>), the start event <c>submitted</c> and the actions <c>approve</c> and <c>reject</c> (the person's decision).
/// Declaring grants nothing: the workflow service identity needs <see cref="SocialPermissions.WorkflowCommand"/> in the tenant.
/// </summary>
public static class ApprovalDeclaration
{
    private static IReadOnlyDictionary<string, string> Titles(string en, string ar) => new Dictionary<string, string> { ["en"] = en, ["ar"] = ar };

    private static JsonElement Schema(string json) => JsonDocument.Parse(json).RootElement.Clone();

    /// <summary>The default workflow the module ships, in the package, next to the assembly. A released file never changes: add a version.</summary>
    public const string DefinitionFile = "Workflows/social-post-approval.v1.json";

    public static ModuleWorkflows Build() => new(new WorkflowDomain(ApprovalWorkflows.Domain, Titles("Social", "التواصل الاجتماعي")), SocialPermissions.WorkflowCommand)
    {
        DefaultWorkflows = [DefinitionFile],
        RecordTypes = [new WorkflowRecordType(ApprovalWorkflows.RecordType, Titles("Social post", "منشور اجتماعي"))],
        Events =
        [
            new WorkflowEventDefinition(ApprovalWorkflows.Submitted, 1, ApprovalWorkflows.RecordType, WorkflowEventKinds.Start,
                ApprovalWorkflows.ConfirmSubmittedPath, Titles("A post was submitted for approval", "أُرسل منشور للموافقة"))
            {
                // The post's version: the engine expects it in the commands that carry out the answer.
                PayloadSchema = Schema("""{"type":"object","properties":{"version":{"type":"integer","minimum":0}},"required":["version"]}""")
            }
        ],
        Actions =
        [
            new WorkflowActionDefinition(ApprovalWorkflows.Approve, 1, ApprovalWorkflows.RecordType, ApprovalWorkflows.ApprovePath,
                Titles("Approve the post", "الموافقة على المنشور"),
                [new WorkflowOutcome(ApprovalWorkflows.Approved, Titles("Approved", "تمت الموافقة"))])
            {
                DecisionPermission = SocialPermissions.PostsApprove, DecisionRequired = true, ApproversPath = ApprovalWorkflows.ApproveApproversPath
            },
            new WorkflowActionDefinition(ApprovalWorkflows.Reject, 1, ApprovalWorkflows.RecordType, ApprovalWorkflows.RejectPath,
                Titles("Reject the post", "رفض المنشور"),
                [new WorkflowOutcome(ApprovalWorkflows.Rejected, Titles("Rejected", "تم الرفض"))])
            {
                InputSchema = Schema("""
                    {"type":"object","properties":{"reason":{"type":"string","title":"Reason","x-titles":{"en":"Reason","ar":"السبب"},
                     "minLength":3,"maxLength":1000,"x-multiline":true}},"required":["reason"]}
                    """),
                DecisionPermission = SocialPermissions.PostsApprove, DecisionRequired = true, ApproversPath = ApprovalWorkflows.RejectApproversPath
            }
        ]
    };
}
