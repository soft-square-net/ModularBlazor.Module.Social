using Microsoft.Extensions.Logging;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Accounts;

/// <summary>
/// What happens to an account's token when the account is disconnected (by an admin, or because the person removed the app or asked for deletion): it is revoked at the
/// network where the network has a documented endpoint, then forgotten in the vault. The local disconnect has already happened and never waits for this: a failure is
/// logged (the network and the kind of error only), the token is kept in the vault under a <see cref="PendingRevocation"/> and tried again later, and after
/// <see cref="PendingRevocation.MaxAttempts"/> failed tries it is forgotten anyway, because keeping a token for ever is worse than leaving it unrevoked.
/// </summary>
public sealed class TokenDisposal(ITokenRevoker revoker, SocialSecrets secrets, IRepository<PendingRevocation> pending, AuditTrail audit, TimeProvider clock, ILoggerFactory loggers)
{
    private readonly ILogger _log = loggers.CreateLogger("soft.square.net.WebApi.Modules.Social.UseCases.Accounts.TokenDisposal");

    /// <summary>Disposes of the token behind <paramref name="reference"/> (null: nothing to do). <paramref name="revokeAtNetwork"/> is false when the network itself already revoked it (TikTok's removal webhook).</summary>
    public async Task DisposeAsync(SocialAccount account, string? reference, bool revokeAtNetwork, CancellationToken ct)
    {
        if (reference is null) return;
        if (!revokeAtNetwork || !revoker.Supports(account.Network))
        {
            await secrets.ForgetTokenAsync(account.Id, reference, ct);
            return;
        }

        string? failure;
        try
        {
            var token = await secrets.RevealTokenAsync(account.Id, reference, ct);
            failure = await TryAsync(account.Network, token, account.OwnApp, ct);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            failure = null; // the token cannot be read any more: there is nothing to revoke
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            failure = e.GetType().Name;
        }

        if (failure is null)
        {
            await secrets.ForgetTokenAsync(account.Id, reference, ct);
            await audit.RecordAsync(AuditActions.TokenRevoked, account.Id, null, $"{account.Network}: revoked at the network", ct);
            return;
        }
        _log.LogWarning("The {Network} token could not be revoked now ({Error}); it will be tried again", account.Network, failure);
        await pending.AddAsync(PendingRevocation.Queue(account.Id, account.Network, reference, account.OwnApp, failure, clock.GetUtcNow()), ct);
        await audit.RecordAsync(AuditActions.TokenRevokeQueued, account.Id, null, $"{account.Network}: revoke failed ({failure}), will be tried again", ct);
    }

    /// <summary>Null: revoked, or the network no longer knows the token. Otherwise a short, token-free reason worth retrying.</summary>
    private async Task<string?> TryAsync(string network, string token, bool ownApp, CancellationToken ct)
    {
        var result = await revoker.RevokeAsync(network, token, ownApp, ct);
        if (result.Ok) return null;
        return result.Error!.Kind switch
        {
            NetworkErrorKind.Token => null, // already invalid: the aim is met
            NetworkErrorKind.Unavailable => "unavailable",
            NetworkErrorKind.RateLimited => "rate-limited",
            _ => "rejected"
        };
    }

    /// <summary>Tries the due revocations of this tenant again. Returns how many were finished (revoked or given up).</summary>
    public async Task<int> RetryDueAsync(int batch, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var finished = 0;
        foreach (var item in await pending.ListAsync(new DueRevocationsSpec(now, Math.Clamp(batch, 1, 200)), ct))
        {
            string? failure;
            try
            {
                var token = await secrets.RevealTokenAsync(item.AccountId, item.SecretRef, ct);
                failure = await TryAsync(item.Network, token, item.OwnApp, ct);
            }
            catch (System.Security.Cryptography.CryptographicException) { failure = null; }
            catch (Exception e) when (e is not OperationCanceledException) { failure = e.GetType().Name; }

            if (failure is null)
            {
                await secrets.ForgetTokenAsync(item.AccountId, item.SecretRef, ct);
                await pending.DeleteAsync(item, ct);
                await audit.RecordAsync(AuditActions.TokenRevoked, item.AccountId, null, $"{item.Network}: revoked at the network (after {item.Attempts} earlier failures)", ct);
                finished++;
            }
            else if (item.Failed(failure, now))
            {
                await secrets.ForgetTokenAsync(item.AccountId, item.SecretRef, ct); // kept long enough: forgotten here, left unrevoked at the network
                await pending.DeleteAsync(item, ct);
                await audit.RecordAsync(AuditActions.TokenRevokeAbandoned, item.AccountId, null, $"{item.Network}: not revoked after {item.Attempts} tries; the token was deleted here", ct);
                finished++;
            }
            else await pending.UpdateAsync(item, ct);
        }
        return finished;
    }
}
