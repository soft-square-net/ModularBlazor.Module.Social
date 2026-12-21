using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Stats;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Scheduling;

/// <summary>
/// The stats poller, a hosted service of the module's container: every <c>Stats:PollSeconds</c> it visits each active tenant in a tenant
/// scope and reads back the numbers and comments of the posts that are due (<see cref="MetricsRunner"/>). Any number of replicas may run it
/// (each post is claimed under a lease). A tenant's failure is logged and does not stop the others. Nothing it logs holds a token.
/// </summary>
public sealed class MetricsPoller(IServiceProvider services, ITenantDirectory tenants, IOptions<SocialOptions> options, ILogger<MetricsPoller> log) : BackgroundService
{
    private readonly string _owner = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Stats.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(10, options.Value.Stats.PollSeconds)));
        try
        {
            do { await RunOnceAsync(stoppingToken); }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <summary>One pass over the tenants; public so a test or an admin tool can run it.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var read = 0;
        foreach (var tenant in tenants.All.Where(t => t.IsActive))
        {
            try
            {
                await using var scope = services.CreateTenantScope(tenant);
                read += await scope.ServiceProvider.GetRequiredService<MetricsRunner>().RunDueAsync(_owner, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log.LogWarning(e, "The stats poller failed for tenant {Tenant}", tenant.Id);
            }
        }
        return read;
    }
}
