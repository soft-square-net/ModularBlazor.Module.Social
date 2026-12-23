using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Contracts.Workflows;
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
        services.AddScoped<UseCases.Accounts.TokenDisposal>();
        services.AddScoped<AccountConnector>();
        services.AddScoped<UseCases.Settings.PlatformApps>();
        services.AddScoped<FacebookPages>();
        services.AddScoped<UseCases.Posts.PostSender>();
        services.AddScoped<UseCases.Posts.DraftGuard>();
        services.AddScoped<UseCases.Events.StoryEventsService>();
        services.AddScoped<UseCases.Events.TournamentEventsService>();
        services.AddScoped<UseCases.Approval.ApprovalSubmitter>();
        services.AddScoped<UseCases.Approval.PostWorkflowRecords>();
        services.AddScoped<UseCases.Approval.ApprovalWorkflow>();
        // The platform's checks of every workflow call (caller, run, area, the person's right).
        services.AddScoped<WorkflowCommandGuard>();
        services.AddScoped<WorkflowEventGuard>();
        services.AddScoped<WorkflowApproversGuard>();
        services.AddScoped<UseCases.Scheduling.ScheduledPostRunner>();
        services.AddScoped<UseCases.Stats.MetricsRunner>();
        services.AddScoped<UseCases.Accounts.CredentialRotation>();
        services.AddScoped<UseCases.Accounts.AccountCredentials>();
        services.AddScoped<UseCases.Accounts.InstagramAccounts>();
        services.AddScoped<UseCases.Accounts.LinkedInOrganizations>();
        services.AddScoped<UseCases.Ports.AppSelection>();
        services.AddScoped<UseCases.Ports.IAppCredentials, UseCases.Accounts.AppCredentials>();
        services.AddScoped<UseCases.Accounts.AppStart>();
        services.AddScoped<UseCases.Stats.UsageBudget>();
        services.AddScoped<UseCases.Stats.CommentPurger>();
        // The public legal pages and Meta's data-deletion callback (plain services: the signed request never passes through the mediator's logging).
        services.AddScoped<UseCases.Legal.LegalSnapshots>();
        services.AddScoped<UseCases.Legal.LegalPagesService>();
        services.AddScoped<UseCases.Legal.DataDeletionService>();
        services.AddScoped<UseCases.Legal.TenantErasure>();
        services.AddScoped<UseCases.Legal.TenantDeauthorization>();
        services.AddScoped<UseCases.Legal.DeauthorizationService>();
        services.AddScoped<UseCases.Legal.TikTokWebhookService>();

        // Content's story events (the same types are the manifest's Subscriptions).
        foreach (var type in UseCases.Events.SocialEvents.ContentTypes)
            services.AddIntegrationHandler<UseCases.Events.StoryEventHandler>(type);
        // Tournament's result events: drafts that say the final score (Module.Tournament is optional; nothing arrives without it).
        foreach (var type in UseCases.Events.TournamentEventTypes.Subscriptions)
            services.AddIntegrationHandler<UseCases.Events.TournamentEventHandler>(type);

        services.AddMediatorSourceGen();
        return services;
    }
}
