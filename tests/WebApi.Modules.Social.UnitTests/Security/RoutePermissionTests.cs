using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using soft.square.net.WebApi.Contracts;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.Web;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Security;

/// <summary>Who may call what: every route needs a signed-in caller with a stated permission, and the secret-moving ones need the manage permission only.</summary>
public class RoutePermissionTests
{
    /// <summary>The module's types; SocialRoutes itself needs Carter, which only the host brings, so it is skipped.</summary>
    private static IEnumerable<Type> LoadableTypes()
    {
        try { return typeof(SocialModule).Assembly.GetTypes(); }
        catch (System.Reflection.ReflectionTypeLoadException e) { return e.Types.OfType<Type>(); }
    }

    /// <summary>Routes marked <c>AllowAnonymous</c>, filled by <see cref="Routes"/>.</summary>
    private static readonly HashSet<string> Anonymous = [];

    /// <summary>The five public legal routes: Meta, Google, TikTok and LinkedIn reviewers and readers open them without signing in.</summary>
    private static readonly string[] LegalRoutes = ["Social_PrivacyPage", "Social_TermsPage", "Social_DataDeletionPage", "Social_DataDeletionStatusPage", "Social_MetaDataDeletion", "Social_MetaDeauthorize", "Social_TikTokWebhook"];

    private static Dictionary<string, string[]> Routes()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddSingleton(NSubstitute.Substitute.For<Mediator.ISender>()); // so a ISender parameter is a service, not a body
        // The workflow engine's routes take the platform's guards and the module's services as services.
        builder.Services.AddSingleton<soft.square.net.WebApi.Contracts.Workflows.WorkflowEventGuard>(_ => null!);
        builder.Services.AddSingleton<soft.square.net.WebApi.Contracts.Workflows.WorkflowCommandGuard>(_ => null!);
        builder.Services.AddSingleton<soft.square.net.WebApi.Contracts.Workflows.WorkflowApproversGuard>(_ => null!);
        builder.Services.AddSingleton<soft.square.net.WebApi.Modules.Social.UseCases.Approval.PostWorkflowRecords>(_ => null!);
        builder.Services.AddSingleton<soft.square.net.WebApi.Modules.Social.UseCases.Approval.ApprovalWorkflow>(_ => null!);
        // The public legal routes take these as services.
        builder.Services.AddSingleton<soft.square.net.WebApi.Modules.Social.UseCases.Legal.LegalPagesService>(_ => null!);
        builder.Services.AddSingleton<soft.square.net.WebApi.Modules.Social.UseCases.Legal.DataDeletionService>(_ => null!);
        builder.Services.AddSingleton<soft.square.net.WebApi.Modules.Social.UseCases.Legal.DeauthorizationService>(_ => null!);
        builder.Services.AddSingleton<soft.square.net.WebApi.Modules.Social.UseCases.Legal.TikTokWebhookService>(_ => null!);
        var app = builder.Build();
        var workflow = app.MapGroup("/workflow");
        soft.square.net.WebApi.Modules.Social.Web.Workflow.WorkflowRoutes.MapConfirmSubmitted(workflow);
        soft.square.net.WebApi.Modules.Social.Web.Workflow.WorkflowRoutes.MapApprovers(workflow, "/a/{id:guid}", "approve");
        soft.square.net.WebApi.Modules.Social.Web.Workflow.WorkflowRoutes.MapApprovers(workflow, "/r/{id:guid}", "reject");
        soft.square.net.WebApi.Modules.Social.Web.Workflow.WorkflowRoutes.MapCommand(workflow, "/ac/{id:guid}", "approve");
        soft.square.net.WebApi.Modules.Social.Web.Workflow.WorkflowRoutes.MapCommand(workflow, "/rc/{id:guid}", "reject");
        // Each endpoint class has a static Map (SocialRoutes lists them; it is not called here because Carter is only loaded by the host).
        foreach (var type in LoadableTypes().Where(t => t.Namespace?.StartsWith(typeof(SocialRoutes).Namespace + ".", StringComparison.Ordinal) == true))
            type.GetMethod("Map", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static, [typeof(IEndpointRouteBuilder)])?.Invoke(null, [app.MapGroup("/" + type.Name)]);
        var map = new Dictionary<string, string[]>();
        foreach (var source in ((IEndpointRouteBuilder)app).DataSources)
            foreach (var endpoint in source.Endpoints.OfType<RouteEndpoint>())
            {
                var name = endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName ?? endpoint.DisplayName ?? "?";
                var requirement = endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>()
                    .SelectMany(p => p.Requirements).OfType<PermissionRequirement>().SingleOrDefault();
                map[name] = requirement is null ? [] : [.. requirement.AnyOf];
                if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null) Anonymous.Add(name);
            }
        return map;
    }

    [Fact]
    public void Every_route_requires_a_permission()
    {
        var routes = Routes();
        Assert.Equal(52 + LegalRoutes.Length, routes.Count);
        Assert.All(routes.Where(r => !LegalRoutes.Contains(r.Key)), r => Assert.NotEmpty(r.Value));
    }

    [Fact]
    public void Exactly_the_legal_routes_are_anonymous_and_none_of_them_names_a_permission()
    {
        var routes = Routes();
        Assert.Equal(LegalRoutes.Order(), Anonymous.Order());
        Assert.All(LegalRoutes, name => Assert.Empty(routes[name]));
    }

    [Theory]
    [InlineData("Social_ConnectTelegram")]
    [InlineData("Social_StartFacebook")]
    [InlineData("Social_CompleteFacebook")]
    [InlineData("Social_SelectFacebookPage")]
    [InlineData("Social_SetPosters")]
    [InlineData("Social_DisconnectAccount")]
    public void Routes_that_move_secrets_need_the_manage_permission_alone(string name) =>
        Assert.Equal([SocialPermissions.AccountsManage], Routes()[name]);

    [Theory]
    [InlineData("Social_PreviewTeaser")]
    [InlineData("Social_PostNow")]
    [InlineData("Social_DeletePost")]
    public void Posting_routes_need_the_publish_permission_alone(string name) =>
        Assert.Equal([SocialPermissions.Publish], Routes()[name]);

    [Fact]
    public void The_workflow_engines_routes_need_the_workflow_command_permission_alone()
    {
        var routes = Routes().Where(r => r.Key.StartsWith("Social_Workflow", StringComparison.Ordinal)).ToList();
        Assert.Equal(5, routes.Count);
        Assert.All(routes, r => Assert.Equal([SocialPermissions.WorkflowCommand], r.Value));
    }

    [Fact]
    public void Approving_needs_its_own_permission_and_the_workflow_identity_is_never_held_while_acting()
    {
        var permissions = new SocialModule().Manifest.Permissions!;
        Assert.Contains(permissions, p => p.Name == SocialPermissions.PostsApprove);
        Assert.True(permissions.Single(p => p.Name == SocialPermissions.WorkflowCommand).BlockedWhileActing);
        Assert.Equal([SocialPermissions.Publish], Routes()["Social_SubmitPost"]);
    }

    [Fact]
    public void Settings_are_read_with_read_or_manage_and_changed_with_manage_alone()
    {
        var routes = Routes();
        Assert.Equal([SocialPermissions.SettingsManage], routes["Social_UpdateSettings"]);
        Assert.Contains(SocialPermissions.SettingsRead, routes["Social_GetSettings"]);
        Assert.DoesNotContain(SocialPermissions.SettingsManage, routes["Social_GetReadiness"]);
    }

    [Fact]
    public void Reading_routes_do_not_open_to_the_publish_only_actions_of_others()
    {
        var routes = Routes();
        Assert.DoesNotContain(SocialPermissions.AccountsManage, routes["Social_ListPosts"]);
        Assert.Contains(SocialPermissions.AnalyticsRead, routes["Social_ListPosts"]);
    }

    [Fact]
    public void The_manifest_declares_every_permission_used_and_blocks_manage_while_acting()
    {
        var manifest = new SocialModule().Manifest;
        var declared = manifest.Permissions!.Select(p => p.Name).ToHashSet();
        Assert.Equal(11, declared.Count);
        Assert.Contains("social.settings.manage", declared);
        Assert.True(manifest.Permissions!.Single(p => p.Name == SocialPermissions.SettingsManage).BlockedWhileActing);
        Assert.Contains("social.accounts.manage", declared);
        Assert.Contains("social.publish", declared);
        Assert.Contains("social.analytics.read", declared);
        Assert.Contains("social.settings.read", declared);
        Assert.All(Routes().Values.SelectMany(v => v), used => Assert.Contains(used, declared));
        Assert.True(manifest.Permissions!.Single(p => p.Name == SocialPermissions.AccountsManage).BlockedWhileActing);
        Assert.False(manifest.Permissions!.Single(p => p.Name == SocialPermissions.Publish).BlockedWhileActing);
        Assert.Equal("social", manifest.Id);
    }

    [Fact]
    public void Facebook_app_values_in_the_defaults_are_empty_placeholders()
    {
        var defaults = new SocialModule().Manifest.DefaultSettings!;
        Assert.Equal("", defaults["Social:Facebook:AppId"]);
        Assert.Equal("", defaults["Social:Facebook:AppSecret"]);
    }
}
