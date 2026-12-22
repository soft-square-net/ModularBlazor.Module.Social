using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Legal;

/// <summary>Disconnects a network user's accounts in <em>every</em> tenant (the platform's app is shared). Implemented over the tenant directory. Returns how many accounts were disconnected.</summary>
public interface IMetaDeauthorization
{
    /// <param name="byExternalId">The id names the account itself (TikTok's open id), and the network has already revoked the token.</param>
    Task<int> DisconnectAsync(IReadOnlyCollection<string> networks, string platformUserId, CancellationToken ct, bool byExternalId = false);
}

/// <summary>
/// One tenant's part of a deauthorization: the person removed the app in Meta, so the accounts they connected through the platform's app are disconnected and their
/// tokens are forgotten in the vault. Nothing else is deleted (comments and numbers go only through the data-deletion flow), and the person's id is kept so that a later
/// data-deletion request still finds the accounts. An account that is already disconnected is left as it is, so repeating the call changes nothing.
/// </summary>
public sealed class TenantDeauthorization(IRepository<SocialAccount> accounts, Accounts.TokenDisposal tokens, AuditTrail audit, TimeProvider clock)
{
    public async Task<int> DisconnectAsync(IReadOnlyCollection<string> networks, string platformUserId, CancellationToken ct, bool byExternalId = false)
    {
        var count = 0;
        var found = byExternalId
            ? await accounts.ListAsync(new AccountsOfExternalUserSpec(networks, platformUserId), ct)
            : await accounts.ListAsync(new AccountsOfPlatformUserSpec(networks, platformUserId), ct);
        foreach (var account in found)
        {
            if (account.Status == AccountStatus.Disconnected) continue;
            var reference = account.Disconnect(clock.GetUtcNow());
            await accounts.UpdateAsync(account, ct);
            await tokens.DisposeAsync(account, reference, revokeAtNetwork: !byExternalId, ct); // the person removed the app: the network has the token revoked already
            // The network only: no person id, name or token.
            await audit.RecordAsync(AuditActions.AccountDisconnected, account.Id, null, $"{account.Network}: the person removed the app", ct);
            count++;
        }
        return count;
    }
}

public enum DeauthorizeOutcome { Done, NotConfigured, Invalid, Failed }

/// <summary>
/// Meta's deauthorize callback. Signed like the data-deletion one (<see cref="MetaSignedRequest"/>, checked before anything is read); a valid one disconnects the
/// person's accounts in every tenant at once. An unknown person is not an error (nothing changes). The signed request and the secret are never logged.
/// </summary>
public sealed class DeauthorizationService(IMetaDeauthorization deauthorization, IOptions<SocialOptions> options, ILoggerFactory loggers)
{
    private readonly ILogger _log = loggers.CreateLogger("soft.square.net.WebApi.Modules.Social.UseCases.Legal.Deauthorization");

    public async Task<DeauthorizeOutcome> ReceiveMetaAsync(string? signedRequest, CancellationToken ct)
    {
        if (!MetaSignedRequest.TryRead(signedRequest, options.Value.Facebook.AppSecret, out var payload, out var refusal))
        {
            _log.LogWarning("A deauthorize callback was refused: {Reason}", refusal); // the reason only
            return refusal == "not-configured" ? DeauthorizeOutcome.NotConfigured : DeauthorizeOutcome.Invalid;
        }
        try
        {
            var count = await deauthorization.DisconnectAsync(DataDeletionService.MetaNetworks, payload!.UserId, ct);
            _log.LogInformation("A deauthorize callback disconnected {Count} account(s)", count);
            return DeauthorizeOutcome.Done;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.LogWarning("A deauthorize callback could not be carried out: {Error}", e.GetType().Name);
            return DeauthorizeOutcome.Failed;
        }
    }
}
