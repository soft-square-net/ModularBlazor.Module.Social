using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Scheduling;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Scheduling;

/// <summary>
/// The module's scheduler, a hosted service of the module's container (it starts and stops with the module). Every
/// <c>Scheduler:PollSeconds</c> it visits each active tenant in a tenant scope and sends the scheduled posts that are due
/// (<see cref="ScheduledPostRunner"/>). Any number of replicas may run it: a post is claimed under a lease first. One
/// tenant's failure is logged and does not stop the others.
/// </summary>
public sealed class SocialScheduler(IServiceProvider services, ITenantDirectory tenants, IOptions<SocialOptions> options, ILogger<SocialScheduler> log) : BackgroundService
{
    private readonly string _owner = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Scheduler.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, options.Value.Scheduler.PollSeconds)));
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
        var sent = 0;
        foreach (var tenant in tenants.All.Where(t => t.IsActive))
        {
            try
            {
                await using var scope = services.CreateTenantScope(tenant);
                sent += await scope.ServiceProvider.GetRequiredService<ScheduledPostRunner>().RunDueAsync(_owner, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log.LogWarning(e, "The scheduler failed for tenant {Tenant}", tenant.Id);
            }
        }
        return sent;
    }
}
