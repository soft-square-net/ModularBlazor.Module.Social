using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using soft.square.net.WebApi.Contracts;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.Web.Configurations;

namespace soft.square.net.WebApi.Modules.Social.Web;

/// <summary>
/// The Social module: its manifest (id, name, version, route prefix, default settings, permissions) and its services.
/// Phase S1: connect a Telegram channel or a Facebook Page, and post a published story to it by hand ("Post now"), with
/// the result kept and shown. No events, no schedule yet (S2).
/// This is the composition root (the Ardalis template's Program.cs): the runtime creates it, reads the manifest and calls
/// <see cref="ConfigureServices"/> on the module's own container; the endpoints are in <see cref="SocialRoutes"/>, mapped
/// under <c>/api/social</c>. Tenant data, schema "social".
/// </summary>
public sealed class SocialModule : IRuntimeModule
{
    public ModuleManifest Manifest { get; } = new("social", "Social", "0.1.0", "social")
    {
        Description = "Social networks for the newsroom: connect the tenant's Telegram channel and Facebook Page, post a published story to them with an editable teaser, and keep the result.",
        DefaultSettings = new Dictionary<string, string?>
        {
            ["Social:MaxPageSize"] = "100",
            ["Social:ApiBaseUrl"] = "http://localhost:5080",
            // The public address of the tenant's site (https://news.example.com): the story's path is added to it.
            ["Social:SiteBaseUrl"] = "",
            ["Social:Telegram:ApiBaseUrl"] = "https://api.telegram.org",
            // The platform's Meta app: set the three values in the host's settings; they are placeholders here, never real.
            ["Social:Facebook:AppId"] = "",
            ["Social:Facebook:AppSecret"] = "",
            ["Social:Facebook:RedirectUri"] = "",
            ["Social:Facebook:GraphBaseUrl"] = "https://graph.facebook.com",
            ["Social:Facebook:DialogBaseUrl"] = "https://www.facebook.com",
            ["Social:Facebook:ApiVersion"] = "v23.0",
            ["Social:Facebook:Scopes"] = "pages_show_list,pages_read_engagement,pages_manage_posts",
            ["Social:Facebook:PostMode"] = "link",
            // YouTube (S4): the platform's Google OAuth client; placeholders here, never real. Set them in the host's settings.
            ["Social:LinkedIn:ClientId"] = "",
            ["Social:LinkedIn:ClientSecret"] = "",
            ["Social:LinkedIn:RedirectUri"] = "",
            ["Social:LinkedIn:CommunityManagementApproved"] = "false",
            ["Social:TikTok:ClientId"] = "",
            ["Social:TikTok:ClientSecret"] = "",
            ["Social:TikTok:RedirectUri"] = "",
            ["Social:TikTok:Audited"] = "false",
            ["Social:OwnApps:Enabled"] = "true",
            ["Social:X:ClientId"] = "",
            ["Social:X:ClientSecret"] = "",
            ["Social:X:RedirectUri"] = "",
            ["Social:X:MonthlySpendCapUsd"] = "0",
            ["Social:X:CostPerPostUsd"] = "0.01",
            ["Social:X:CostPerReadUsd"] = "0.005",
            ["Social:X:AttachImage"] = "false",
            ["Social:Instagram:RedirectUri"] = "",
            ["Social:Instagram:AppReviewed"] = "false",
            ["Social:Instagram:ImageHosts"] = "",
            ["Social:Stats:Enabled"] = "true",
            ["Social:Stats:PollSeconds"] = "60",
            ["Social:Stats:MaxAgeDays"] = "90",
            ["Social:Stats:ReadComments"] = "true",
            ["Social:Stats:CommentRetentionDays"] = "180",
            ["Social:Stats:PurgeCommentsOnUnpublish"] = "true",
            ["Social:Stats:PublishSnapshots"] = "false",
            ["Social:Stats:YouTubeDailyUnits"] = "300",
            ["Social:Stats:FacebookDailyCalls"] = "2000",
            ["Social:YouTube:ClientId"] = "",
            ["Social:YouTube:ClientSecret"] = "",
            ["Social:YouTube:RedirectUri"] = "",
            ["Social:YouTube:AuthorizeUrl"] = "https://accounts.google.com/o/oauth2/v2/auth",
            ["Social:YouTube:TokenUrl"] = "https://oauth2.googleapis.com/token",
            ["Social:YouTube:ApiBaseUrl"] = "https://www.googleapis.com/youtube/v3",
            ["Social:YouTube:UploadUrl"] = "https://www.googleapis.com/upload/youtube/v3/videos",
            ["Social:YouTube:Scopes"] = "https://www.googleapis.com/auth/youtube.upload https://www.googleapis.com/auth/youtube.readonly https://www.googleapis.com/auth/youtube.force-ssl",
            // false until Google confirms the audit of the API project: until then YouTube keeps every upload private (the pages say so).
            ["Social:YouTube:ApiProjectAudited"] = "false",
            ["Social:YouTube:DefaultPrivacy"] = "private",
            ["Social:YouTube:CategoryId"] = "25",
            ["Social:YouTube:RequiresApproval"] = "true",
            ["Social:YouTube:AuthorMayApprove"] = "false",
            ["Social:YouTube:ChunkMegabytes"] = "8",
            ["Social:YouTube:MaxVideoMegabytes"] = "4096",
            ["Social:YouTube:EmbedHost"] = "www.youtube-nocookie.com",
            ["Social:YouTube:SourceHosts"] = "",
            // "organization" reads the legal entity from Module.Organization; "stub" is for development without it.
            // The id of the Elsa definition that asks the approvers (author it in Elsa Studio).
            ["Social:Approval:Definition"] = "social-post-approval",
            // Links: UTM tags added to the story's address in a post.
            ["Social:Utm:Enabled"] = "true",
            ["Social:Utm:Medium"] = "social",
            ["Social:Utm:Campaign"] = "newsroom",
            // The scheduler (scheduled posts and their retries): poll, lease and retry settings.
            ["Social:Scheduler:Enabled"] = "true",
            ["Social:Scheduler:PollSeconds"] = "30",
            ["Social:Scheduler:LeaseSeconds"] = "120",
            ["Social:Scheduler:BatchSize"] = "10",
            ["Social:Scheduler:MaxAttempts"] = "3",
            ["Social:Scheduler:RetryMinutes"] = "5",
            ["Social:LegalEntity:Source"] = "organization",
            // For the stub only: Until Organization's legal-entity contract exists the check is a stub: "true" means complete.
            ["Social:LegalEntity:StubComplete"] = "true"
        },
        Permissions = SocialPermissions.All,
        Subscriptions = UseCases.Events.SocialEvents.Subscriptions,
        // The approval workflow: a post that needs approval is put to an approver by the workflow engine (see the README).
        Workflows = Workflow.ApprovalDeclaration.Build()
    };

    public void ConfigureServices(IServiceCollection services, IConfiguration settings) => services.AddServiceConfigs(settings);
}
