using Microsoft.Extensions.DependencyInjection;
using soft.square.net.WebApi.Data.Messaging;
using soft.square.net.WebApi.Modules.Social.UseCases.Approval;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Data;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure;

public static class InfrastructureServiceExtensions
{
    /// <summary>
    /// The module's data access, in the module's own container: the tenant DbContext, and through it
    /// <c>IRepository&lt;T&gt;</c> / <c>IReadRepository&lt;T&gt;</c> for every aggregate root, and the domain event dispatcher.
    /// The connection comes from the tenant, so there is no connection string here. Also the network providers and the story
    /// source behind UseCases' ports.
    /// <para>Every HttpClient that carries a token or the caller's access token has its logging removed
    /// (<c>RemoveAllLoggers</c>): the default handler writes the full request address, and a Telegram token is in it.</para>
    /// </summary>
    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services)
    {
        services.AddTenantDbContext<SocialDbContext>();
        // The inbox and outbox of the module's integration events (Content's story events in, workflow notices out).
        services.AddIntegrationEvents<SocialDbContext>(o => o.Source = "social");
        services.AddScoped<IAppliedCommandStore, Approval.AppliedCommandStore>();

        services.AddHttpClient(TelegramNetwork.ClientName, http => http.Timeout = NetworkHttp.Timeout).RemoveAllLoggers();
        services.AddHttpClient(FacebookNetwork.ClientName, http => http.Timeout = NetworkHttp.Timeout).RemoveAllLoggers();
        // The upload sends chunks of megabytes: a longer timeout. The file's host is read without following redirects (they could leave the allowed hosts).
        services.AddHttpClient(YouTubeNetwork.ClientName, http => http.Timeout = TimeSpan.FromMinutes(5)).RemoveAllLoggers();
        services.AddHttpClient(YouTubeNetwork.SourceClientName, http => http.Timeout = TimeSpan.FromMinutes(30)).RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddHttpClient(XNetwork.ClientName, http => http.Timeout = NetworkHttp.Timeout).RemoveAllLoggers();
        services.AddHttpClient(LinkedInNetwork.ClientName, http => http.Timeout = NetworkHttp.Timeout).RemoveAllLoggers();
        // The video upload sends chunks of megabytes.
        services.AddHttpClient(TikTokNetwork.ClientName, http => http.Timeout = TimeSpan.FromMinutes(5)).RemoveAllLoggers();
        services.AddHttpClient(SocialGateway.ClientName, http => http.Timeout = TimeSpan.FromSeconds(20)).RemoveAllLoggers();

        services.AddScoped<ISocialNetwork, TelegramNetwork>();
        services.AddScoped<ISocialNetwork, FacebookNetwork>();
        services.AddScoped<ISocialNetwork, LinkedInNetwork>();
        services.AddScoped<ILinkedInOAuth, LinkedInOAuth>();
        services.AddScoped<ILinkedInClient, LinkedInClient>();
        services.AddScoped<ISocialNetwork, TikTokNetwork>();
        services.AddScoped<ITikTokOAuth, TikTokOAuth>();
        services.AddScoped<ITikTokClient, TikTokClient>();
        services.AddScoped<IAccountLeases, Data.AccountLeases>();
        services.AddScoped<ITokenRevoker, TokenRevoker>();
        services.AddScoped<IUsageCounter, Data.UsageCounter>();
        services.AddScoped<FacebookOAuth>();
        services.AddScoped<IFacebookOAuth>(sp => sp.GetRequiredService<FacebookOAuth>());
        services.AddScoped<ISocialNetwork, XNetwork>();
        services.AddScoped<IXOAuth, XOAuth>();
        services.AddScoped<IXClient, XClient>();
        services.AddScoped<ISocialNetwork, InstagramNetwork>();
        services.AddScoped<IInstagramOAuth, InstagramOAuth>();
        services.AddScoped<IInstagramClient, InstagramClient>();
        services.AddScoped<ISocialNetwork, YouTubeNetwork>();
        services.AddScoped<IYouTubeOAuth, YouTubeOAuth>();
        services.AddScoped<IYouTubeClient, YouTubeClient>();
        services.AddScoped<IVideoSource, HttpVideoSource>();

        services.AddHostedService<Scheduling.SocialScheduler>();
        services.AddHostedService<Scheduling.MetricsPoller>();
        services.AddSingleton<UseCases.Legal.IMetaErasure, Scheduling.TenantsErasure>();
        services.AddSingleton<UseCases.Legal.IMetaDeauthorization, Scheduling.TenantsDeauthorization>();
        services.AddHostedService<Scheduling.DataDeletionProcessor>();

        services.AddHttpContextAccessor();
        services.AddScoped<SocialGateway>();
        services.AddScoped<IPublishedStorySource, ContentStorySource>();
        services.AddScoped<IPublishedTournamentSource, TournamentPublicSource>();
        services.AddScoped<StubLegalEntityStatusReader>();
        services.AddScoped<OrganizationLegalEntityStatusReader>();
        services.AddScoped<ILegalEntityStatusReader>(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<SocialOptions>>().Value.LegalEntity.Source
            .Equals("stub", StringComparison.OrdinalIgnoreCase)
            ? sp.GetRequiredService<StubLegalEntityStatusReader>()
            : sp.GetRequiredService<OrganizationLegalEntityStatusReader>());
        return services;
    }
}
