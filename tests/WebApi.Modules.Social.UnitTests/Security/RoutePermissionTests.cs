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

    private static Dictionary<string, string[]> Routes()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddSingleton(NSubstitute.Substitute.For<Mediator.ISender>()); // so a ISender parameter is a service, not a body
        var app = builder.Build();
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
            }
        return map;
    }

    [Fact]
    public void Every_route_requires_a_permission()
    {
        var routes = Routes();
        Assert.Equal(21, routes.Count);
        Assert.All(routes, r => Assert.NotEmpty(r.Value));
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
        Assert.Equal(6, declared.Count);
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
