using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Legal;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Scheduling;

/// <summary>
/// Removes a network user's data in every active tenant, each in its own tenant scope (the platform's Meta app is shared, so one person may have connected
/// accounts in several tenants). A tenant that fails stops the whole removal: the request stays open and is tried again, so a person is never told it is
/// done while one tenant still holds their data.
/// </summary>
public sealed class TenantsErasure(IServiceProvider services, ITenantDirectory tenants) : IMetaErasure
{
    public async Task<ErasureResult> EraseAsync(IReadOnlyCollection<string> networks, string platformUserId, CancellationToken ct, bool byExternalId = false)
    {
        if (string.IsNullOrWhiteSpace(platformUserId)) return ErasureResult.None;
        var total = ErasureResult.None;
        foreach (var tenant in tenants.All.Where(t => t.IsActive))
        {
            await using var scope = services.CreateTenantScope(tenant);
            total = total.Plus(await scope.ServiceProvider.GetRequiredService<TenantErasure>().EraseAsync(networks, platformUserId, ct, byExternalId));
        }
        return total;
    }
}

/// <summary>Disconnects a network user's accounts in every active tenant, each in its own tenant scope; a failing tenant fails the whole call (the answer is then not "done").</summary>
public sealed class TenantsDeauthorization(IServiceProvider services, ITenantDirectory tenants) : IMetaDeauthorization
{
    public async Task<int> DisconnectAsync(IReadOnlyCollection<string> networks, string platformUserId, CancellationToken ct, bool byExternalId = false)
    {
        if (string.IsNullOrWhiteSpace(platformUserId)) return 0;
        var total = 0;
        foreach (var tenant in tenants.All.Where(t => t.IsActive))
        {
            await using var scope = services.CreateTenantScope(tenant);
            total += await scope.ServiceProvider.GetRequiredService<TenantDeauthorization>().DisconnectAsync(networks, platformUserId, ct, byExternalId);
        }
        return total;
    }
}

/// <summary>
/// A hosted service of the module. Every <c>Legal:ProcessorSeconds</c> it visits each active tenant and carries out the data-deletion requests
/// that the tenant received (<see cref="DataDeletionService.ProcessDueAsync"/>). Safe to run on any number of replicas: completing an already completed
/// request is a no-op, and a removal only disconnects and deletes.
/// </summary>
public sealed class DataDeletionProcessor(IServiceProvider services, ITenantDirectory tenants, IMetaErasure erasure, IOptions<SocialOptions> options, ILogger<DataDeletionProcessor> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Legal.ProcessorEnabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, options.Value.Legal.ProcessorSeconds)));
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
        var done = 0;
        foreach (var tenant in tenants.All.Where(t => t.IsActive))
        {
            try
            {
                await using var scope = services.CreateTenantScope(tenant);
                done += await scope.ServiceProvider.GetRequiredService<DataDeletionService>().ProcessDueAsync(erasure, options.Value.Legal.ProcessorBatch, ct);
                // Tokens whose revoke at the network failed when the account was disconnected: tried again, and forgotten after the last try.
                done += await scope.ServiceProvider.GetRequiredService<TokenDisposal>().RetryDueAsync(options.Value.Legal.ProcessorBatch, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log.LogWarning(e, "The data-deletion processor failed for tenant {Tenant}", tenant.Id);
            }
        }
        return done;
    }
}
