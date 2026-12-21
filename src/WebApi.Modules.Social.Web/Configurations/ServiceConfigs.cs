using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using soft.square.net.WebApi.Modules.Social.Infrastructure;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Web.Configurations;

public static class ServiceConfigs
{
    /// <summary>
    /// Everything the module registers, in the module's own container (never the host's): settings, data access, any
    /// services the use cases share, and the mediator with every handler.
    /// </summary>
    public static IServiceCollection AddServiceConfigs(this IServiceCollection services, IConfiguration settings)
    {
        services.Configure<SocialOptions>(settings.GetSection("Social"));
        services.AddInfrastructureServices();

        // Services shared by several use cases (handlers themselves need no registration).
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<SocialNetworks>();
        services.AddScoped<SocialSecrets>();
        services.AddScoped<AuditTrail>();
        services.AddScoped<AccountConnector>();
        services.AddScoped<UseCases.Settings.PlatformApps>();
        services.AddScoped<FacebookPages>();

        services.AddMediatorSourceGen();
        return services;
    }
}
