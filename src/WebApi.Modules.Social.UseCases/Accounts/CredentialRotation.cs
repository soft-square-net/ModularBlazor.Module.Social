using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Accounts;

/// <summary>
/// A network that replaces the credential every time it is used (X's refresh token) tells it here (one per request scope); whoever made the call then saves
/// the new one through <see cref="AccountCredentials"/> — <b>also when the call failed</b>, because the old credential is already dead.
/// </summary>
public sealed class CredentialRotation
{
    private string? _next;
    public void Set(string credential) => _next = credential;
    public string? Take() { var n = _next; _next = null; return n; }
}

/// <summary>Saves a rotated credential: new vault item, account points to it, the old item is forgotten. Nothing of the credential is logged or audited.</summary>
public sealed class AccountCredentials(CredentialRotation rotation, SocialSecrets secrets, IRepository<SocialAccount> accounts, AuditTrail audit, IAccountLeases leases, Microsoft.Extensions.Options.IOptions<SocialOptions> options, AppSelection? selection = null)
{
    private static readonly IAsyncDisposable None = new NoLease();
    private sealed class NoLease : IAsyncDisposable { public ValueTask DisposeAsync() => ValueTask.CompletedTask; }

    /// <summary>
    /// Run a call that may rotate the credential inside this: the account is reloaded once it is yours, so the token reference is the newest one.
    /// A network that does not rotate gets a no-op. Null: another call on the account is still running (retry later, it is not a failure).
    /// </summary>
    public Task<IAsyncDisposable?> LockAsync(SocialAccount account, bool rotates, CancellationToken ct)
    {
        selection?.Use(account.OwnApp); // the account's calls go through the app that issued its token
        return LockCoreAsync(account, rotates, ct);
    }

    private Task<IAsyncDisposable?> LockCoreAsync(SocialAccount account, bool rotates, CancellationToken ct) =>
        rotates ? leases.ClaimAsync(account, TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(options.Value.AccountLockWaitSeconds), ct) : Task.FromResult<IAsyncDisposable?>(None);

    public async Task SaveRotatedAsync(SocialAccount account, CancellationToken ct)
    {
        if (rotation.Take() is not { Length: > 0 } next) return;
        var reference = await secrets.StoreTokenAsync(account.Id, next, ct);
        var old = account.RotateSecret(reference);
        await accounts.UpdateAsync(account, ct);
        if (old is not null && old != reference) await secrets.ForgetTokenAsync(account.Id, old, ct);
        await audit.RecordAsync(AuditActions.AccountTokenRotated, account.Id, null, $"{account.Network}: the network issued a new token", ct);
    }
}
