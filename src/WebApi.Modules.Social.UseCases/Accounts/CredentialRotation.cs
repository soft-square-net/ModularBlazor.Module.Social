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
public sealed class AccountCredentials(CredentialRotation rotation, SocialSecrets secrets, IRepository<SocialAccount> accounts, AuditTrail audit)
{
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
