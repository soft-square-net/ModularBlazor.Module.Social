using Carter;
using Accounts = soft.square.net.WebApi.Modules.Social.Web.Accounts;
using Settings = soft.square.net.WebApi.Modules.Social.Web.Settings;
using Rules = soft.square.net.WebApi.Modules.Social.Web.Rules;
using Workflow = soft.square.net.WebApi.Modules.Social.Web.Workflow;
using Stats = soft.square.net.WebApi.Modules.Social.Web.Stats;
using Videos = soft.square.net.WebApi.Modules.Social.Web.Videos;
using Posts = soft.square.net.WebApi.Modules.Social.Web.Posts;
using LegalPages = soft.square.net.WebApi.Modules.Social.Web.Legal;

namespace soft.square.net.WebApi.Modules.Social.Web;

/// <summary>
/// The module's route table, and its only Carter module (the runtime maps the Carter modules of the entry assembly, under
/// <c>/api/social</c>). Every endpoint is listed here once. A new endpoint: add its file under the resource folder, then one
/// line here.
/// </summary>
public sealed class SocialRoutes : ICarterModule
{
    public void AddRoutes(IEndpointRouteBuilder app)
    {
        // Problem details for domain rules and lost races, on the module's own group (module code, unloads with it).
        var accounts = app.MapGroup("/accounts").WithTags("Accounts").AddEndpointFilter<SocialProblemsFilter>();
        Accounts.GetReadiness.Map(app.MapGroup("/readiness").WithTags("Accounts").AddEndpointFilter<SocialProblemsFilter>());
        Accounts.List.Map(accounts);
        Accounts.ConnectTelegram.Map(accounts);
        Accounts.StartFacebook.Map(accounts);
        Accounts.CompleteFacebook.Map(accounts);
        Accounts.SelectFacebookPage.Map(accounts);
        Accounts.StartYouTube.Map(accounts);
        Accounts.CompleteYouTube.Map(accounts);
        Accounts.StartX.Map(accounts);
        Accounts.CompleteX.Map(accounts);
        Accounts.StartInstagram.Map(accounts);
        Accounts.CompleteInstagram.Map(accounts);
        Accounts.SelectInstagramAccount.Map(accounts);
        Accounts.StartLinkedIn.Map(accounts);
        Accounts.CompleteLinkedIn.Map(accounts);
        Accounts.SelectLinkedInOrganization.Map(accounts);
        Accounts.StartTikTok.Map(accounts);
        Accounts.CompleteTikTok.Map(accounts);
        Accounts.SetPosters.Map(accounts);

        var apps = app.MapGroup("/apps").WithTags("Accounts").AddEndpointFilter<SocialProblemsFilter>();
        Accounts.ListOwnApps.Map(apps);
        Accounts.SetOwnApp.Map(apps);
        Accounts.RemoveOwnApp.Map(apps);
        Accounts.Disconnect.Map(accounts);

        var settings = app.MapGroup("/settings").WithTags("Settings").AddEndpointFilter<SocialProblemsFilter>();
        Settings.GetSettings.Map(settings);
        Settings.UpdateSettings.Map(settings);

        var posts = app.MapGroup("/posts").WithTags("Posts").AddEndpointFilter<SocialProblemsFilter>();
        Posts.PreviewTeaser.Map(app.MapGroup("/teaser").WithTags("Posts").AddEndpointFilter<SocialProblemsFilter>());
        Posts.List.Map(posts);
        Posts.PostNow.Map(posts);
        Posts.Delete.Map(posts);
        Posts.Send.Map(posts);
        Posts.Schedule.Map(posts);
        Posts.Cancel.Map(posts);
        Posts.Submit.Map(posts);

        var videos = app.MapGroup("/videos").WithTags("Videos").AddEndpointFilter<SocialProblemsFilter>();
        Videos.ListVideos.Map(videos);
        Videos.CreateVideoDraft.Map(videos);
        Videos.ListEmbeds.Map(videos);
        Videos.GetVideo.Map(videos);
        Videos.UpdateVideo.Map(videos);

        var stats = app.MapGroup("/stats").WithTags("Stats").AddEndpointFilter<SocialProblemsFilter>();
        Stats.GetStoryStats.Map(stats);
        Stats.GetPostStats.Map(stats);
        Stats.RefreshPostStats.Map(stats);
        Stats.ListPostComments.Map(stats);
        Stats.PurgePostComments.Map(stats);

        // The workflow engine's routes, under the paths the manifest declares (workflow/posts/{id}/...).
        var workflow = app.MapGroup("/workflow/posts").WithTags("Workflow").AddEndpointFilter<SocialProblemsFilter>();
        Workflow.WorkflowRoutes.MapConfirmSubmitted(workflow);
        Workflow.WorkflowRoutes.MapApprovers(workflow, "/{id:guid}/approve-approvers", "approve");
        Workflow.WorkflowRoutes.MapApprovers(workflow, "/{id:guid}/reject-approvers", "reject");
        Workflow.WorkflowRoutes.MapCommand(workflow, "/{id:guid}/approve", "approve");
        Workflow.WorkflowRoutes.MapCommand(workflow, "/{id:guid}/reject", "reject");

        // Public and anonymous: the legal pages and Meta's data-deletion callback (not in the OpenAPI document).
        var legal = app.MapGroup("/legal").WithTags("Legal");
        LegalPages.GetPrivacyPage.Map(legal);
        LegalPages.GetTermsPage.Map(legal);
        LegalPages.GetDataDeletionPage.Map(legal);
        LegalPages.GetDeletionStatusPage.Map(legal);
        LegalPages.ReceiveMetaDeletion.Map(legal);
        LegalPages.ReceiveMetaDeauthorize.Map(legal);
        LegalPages.ReceiveTikTokWebhook.Map(legal);

        var rules = app.MapGroup("/rules").WithTags("Rules").AddEndpointFilter<SocialProblemsFilter>();
        Rules.ListRules.Map(rules);
        Rules.CreateRule.Map(rules);
        Rules.UpdateRule.Map(rules);
        Rules.DeleteRule.Map(rules);
    }
}
