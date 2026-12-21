using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Accounts;

/// <summary>The app a network's calls use: the platform's (from the settings) or the tenant's own (client id in the row, secret in the vault, read for the one call).</summary>
public sealed class AppCredentials(AppSelection selection, IRepository<TenantApp> apps, SocialSecrets secrets, IOptions<SocialOptions> options) : IAppCredentials
{
    public async Task<AppCredential?> ResolveAsync(string network, CancellationToken ct)
    {
        if (!selection.Own) return Platform(network, options.Value);
        var app = await apps.FirstOrDefaultAsync(new TenantAppByNetworkSpec(network), ct);
        if (app is null) return null;
        try { return new AppCredential(app.ClientId, await secrets.RevealAppSecretAsync(app.Id, app.SecretRef, ct), true); }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }

    public static AppCredential? Platform(string network, SocialOptions o)
    {
        var (id, secret) = network switch
        {
            SocialNetworkKeys.YouTube => (o.YouTube.ClientId, o.YouTube.ClientSecret),
            SocialNetworkKeys.X => (o.X.ClientId, o.X.ClientSecret),
            SocialNetworkKeys.LinkedIn => (o.LinkedIn.ClientId, o.LinkedIn.ClientSecret),
            SocialNetworkKeys.TikTok => (o.TikTok.ClientId, o.TikTok.ClientSecret),
            _ => ("", "")
        };
        return id.Length == 0 || secret.Length == 0 ? null : new AppCredential(id, secret, false);
    }
}

/// <summary>
/// The checks every sign-in start makes. A platform app needs the legal data with the signer and the contact mailbox (the platform answers for it to the network).
/// A tenant's own app does not: the tenant registered it, so the tenant answers for its review and terms, and only the ordinary legal data is needed.
/// </summary>
public sealed class AppStart(AccountConnector connector, Settings.PlatformApps apps, IRepository<TenantApp> tenantApps, IOptions<SocialOptions> options, AppSelection selection)
{
    public async Task<Result> CheckAsync(string network, bool ownApp, bool platformConfigured, string notSetUp, CancellationToken ct)
    {
        selection.Use(ownApp);
        if (ownApp)
        {
            if (!options.Value.OwnApps.Enabled) return Result.Conflict("Using your own app is not allowed on this platform.");
            if (!SocialNetworkKeys.TakesOwnApp(network)) return Result.Invalid(new ValidationError($"The network '{network}' does not take your own app."));
            if (await tenantApps.FirstOrDefaultAsync(new TenantAppByNetworkSpec(network), ct) is null) return Result.Conflict("Register your app for this network first (its client id and secret).");
            return await connector.CheckReadyAsync(platformApps: false, ct);
        }
        if (!platformConfigured) return Result.Conflict(notSetUp);
        var ready = await connector.CheckReadyAsync(platformApps: true, ct);
        return ready.IsSuccess ? await apps.CheckReadyAsync(ct) : ready;
    }

    /// <summary>The own app's client id (for a network whose authorize address is built from it), or null.</summary>
    public async Task<string?> OwnClientIdAsync(string network, bool ownApp, CancellationToken ct) =>
        ownApp ? (await tenantApps.FirstOrDefaultAsync(new TenantAppByNetworkSpec(network), ct))?.ClientId : null;
}

/// <summary>What the Accounts page shows of a tenant's own app: the client id and whether a secret is stored. Never the secret.</summary>
public sealed record OwnAppDto(string Network, bool Registered, string? ClientId, DateTimeOffset? SetAt, string? SetBy, bool Allowed);

public sealed record ListOwnAppsQuery : IQuery<Result<IReadOnlyList<OwnAppDto>>>;

public sealed class ListOwnAppsHandler(IReadRepository<TenantApp> apps, IOptions<SocialOptions> options) : IQueryHandler<ListOwnAppsQuery, Result<IReadOnlyList<OwnAppDto>>>
{
    public async ValueTask<Result<IReadOnlyList<OwnAppDto>>> Handle(ListOwnAppsQuery query, CancellationToken ct)
    {
        var have = (await apps.ListAsync(new TenantAppsSpec(), ct)).ToDictionary(a => a.Network);
        var allowed = options.Value.OwnApps.Enabled;
        return Result.Success<IReadOnlyList<OwnAppDto>>([.. SocialNetworkKeys.All.Where(SocialNetworkKeys.TakesOwnApp).Select(n =>
            have.TryGetValue(n, out var a) ? new OwnAppDto(n, true, a.ClientId, a.SetAt, a.SetBy, allowed) : new OwnAppDto(n, false, null, null, null, allowed))]);
    }
}

/// <summary>Registers (or replaces) the tenant's own app for a network. The secret is write-only.</summary>
public sealed record SetOwnAppCommand(string Network, string ClientId, string ClientSecret) : ICommand<Result<OwnAppDto>>;

public sealed class SetOwnAppHandler(IRepository<TenantApp> apps, IRepository<SocialAccount> accounts, SocialSecrets secrets, AuditTrail audit, IAccessScopes access,
    IOptions<SocialOptions> options, TimeProvider clock) : ICommandHandler<SetOwnAppCommand, Result<OwnAppDto>>
{
    public async ValueTask<Result<OwnAppDto>> Handle(SetOwnAppCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<OwnAppDto>.Unauthorized("Sign in first.");
        if (!options.Value.OwnApps.Enabled) return Result<OwnAppDto>.Conflict("Using your own app is not allowed on this platform.");
        if (!SocialNetworkKeys.TakesOwnApp(command.Network)) return Result<OwnAppDto>.Invalid(new ValidationError($"The network '{command.Network}' does not take your own app."));
        if (string.IsNullOrWhiteSpace(command.ClientId) || command.ClientId.Trim().Length > TenantApp.ClientIdLength) return Result<OwnAppDto>.Invalid(new ValidationError("The app's client id is needed."));
        if (string.IsNullOrWhiteSpace(command.ClientSecret) || command.ClientSecret.Length > 1000) return Result<OwnAppDto>.Invalid(new ValidationError("The app's client secret is needed."));

        var existing = await apps.FirstOrDefaultAsync(new TenantAppByNetworkSpec(command.Network), ct);
        var now = clock.GetUtcNow();
        if (existing is null)
        {
            var id = Guid.NewGuid();
            var reference = await secrets.StoreAppSecretAsync(id, command.ClientSecret, ct);
            var app = TenantApp.Create(id, command.Network, command.ClientId, reference, me, now);
            await apps.AddAsync(app, ct);
            await audit.RecordAsync(AuditActions.OwnAppSet, null, null, $"{command.Network}: own app {app.ClientId} registered", ct);
            return new OwnAppDto(app.Network, true, app.ClientId, app.SetAt, app.SetBy, true);
        }

        // The accounts connected through it hold tokens of that app: a different app would leave them all dead. A new secret of the same app is fine.
        if (!string.Equals(existing.ClientId, command.ClientId.Trim(), StringComparison.Ordinal)
            && (await accounts.ListAsync(new AccountsListSpec(false), ct)).Any(a => a.OwnApp && a.Network == command.Network))
            return Result<OwnAppDto>.Conflict("Accounts are connected through the current app: disconnect them before registering a different app (a new secret of the same app is allowed).");
        var newRef = await secrets.StoreAppSecretAsync(existing.Id, command.ClientSecret, ct);
        var old = existing.Replace(command.ClientId, newRef, me, now);
        await apps.UpdateAsync(existing, ct);
        await secrets.ForgetAppSecretAsync(existing.Id, old, ct);
        await audit.RecordAsync(AuditActions.OwnAppSet, null, null, $"{command.Network}: own app {existing.ClientId} replaced", ct);
        return new OwnAppDto(existing.Network, true, existing.ClientId, existing.SetAt, existing.SetBy, true);
    }
}

public sealed record RemoveOwnAppCommand(string Network) : ICommand<Result>;

public sealed class RemoveOwnAppHandler(IRepository<TenantApp> apps, IRepository<SocialAccount> accounts, SocialSecrets secrets, AuditTrail audit, IAccessScopes access)
    : ICommandHandler<RemoveOwnAppCommand, Result>
{
    public async ValueTask<Result> Handle(RemoveOwnAppCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 }) return Result.Unauthorized("Sign in first.");
        var app = await apps.FirstOrDefaultAsync(new TenantAppByNetworkSpec(command.Network ?? ""), ct);
        if (app is null) return Result.NotFound("No own app is registered for this network.");
        if ((await accounts.ListAsync(new AccountsListSpec(true), ct)).Any(a => a.OwnApp && a.Network == app.Network && a.Status != AccountStatus.Disconnected))
            return Result.Conflict("Accounts are connected through this app: disconnect them first.");
        await apps.DeleteAsync(app, ct);
        await secrets.ForgetAppSecretAsync(app.Id, app.SecretRef, ct);
        await audit.RecordAsync(AuditActions.OwnAppRemoved, null, null, $"{app.Network}: own app {app.ClientId} removed", ct);
        return Result.Success();
    }
}
