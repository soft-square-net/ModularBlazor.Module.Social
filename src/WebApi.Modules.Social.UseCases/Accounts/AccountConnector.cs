using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Accounts;

/// <summary>
/// Connects an account: asks the network to confirm it, keeps the token in the vault (write-only), saves the account and
/// audits it. Connecting the same account again replaces its token. Shared by the Telegram and Facebook use cases.
/// </summary>
public sealed class AccountConnector(SocialNetworks networks, SocialSecrets secrets, IRepository<SocialAccount> accounts, AuditTrail audit,
    IAccessScopes access, TimeProvider clock, ILegalEntityStatusReader legal, CredentialRotation? rotation = null, AppSelection? selection = null, Legal.LegalSnapshots? legalCopy = null)
{
    /// <summary>The Connect gate: the legal-entity data the reviews need is complete.</summary>
    public async Task<Result> CheckReadyAsync(bool platformApps, CancellationToken ct)
    {
        var status = await legal.GetStatusAsync(ct);
        if (legalCopy is not null) await legalCopy.RefreshAsync(status, ct); // the anonymous legal pages are drawn from this copy
        // A platform app (Facebook) also needs the signer of its developer terms; a Telegram channel does not.
        var missing = platformApps ? status.MissingForPlatformApps : status.MissingFields;
        return missing.Count == 0
            ? Result.Success()
            : Result.Conflict($"The organisation's legal data is not complete (missing: {string.Join(", ", missing)}). Fill it in before connecting an account.");
    }

    public async Task<Result<AccountDto>> ConnectAsync(string network, string credential, string target, CancellationToken ct, bool ownApp = false, string? platformUserId = null)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<AccountDto>.Unauthorized("Sign in first.");
        // A platform app needs the signer; a tenant's own app does not (the tenant answers for it).
        var ready = await CheckReadyAsync(!ownApp && network is SocialNetworkKeys.Facebook or SocialNetworkKeys.YouTube or SocialNetworkKeys.X or SocialNetworkKeys.Instagram or SocialNetworkKeys.LinkedIn or SocialNetworkKeys.TikTok, ct);
        if (!ready.IsSuccess) return ready.As<AccountDto>();

        var provider = networks.Get(network);
        if (provider is null) return Result<AccountDto>.Invalid(new ValidationError($"The network '{network}' is not available."));

        selection?.Use(ownApp);
        var confirmed = await provider.ConnectAsync(new ConnectRequest(credential, target), ct);
        if (!confirmed.Ok) return confirmed.Error!.ToResult<AccountDto>();
        var found = confirmed.Value!;
        // X replaces the refresh token when it is used (the connect call used it): keep the new one, the one that came in is dead.
        if (rotation?.Take() is { Length: > 0 } rotated) credential = rotated;

        var now = clock.GetUtcNow();
        var existing = await accounts.FirstOrDefaultAsync(new AccountByExternalIdSpec(network, found.ExternalId), ct);
        SocialAccount account;
        if (existing is null)
        {
            var id = Guid.NewGuid();
            var reference = await secrets.StoreTokenAsync(id, credential, ct);
            account = SocialAccount.Connect(id, network, found.ExternalId, found.DisplayName, reference, me, now, ownApp, ownApp ? null : platformUserId);
            await accounts.AddAsync(account, ct);
        }
        else
        {
            var reference = await secrets.StoreTokenAsync(existing.Id, credential, ct);
            var old = existing.Reconnect(found.DisplayName, reference, me, now, ownApp, ownApp ? null : platformUserId);
            await accounts.UpdateAsync(existing, ct);
            if (old is not null && old != reference) await secrets.ForgetTokenAsync(existing.Id, old, ct);
            account = existing;
        }

        await audit.RecordAsync(AuditActions.AccountConnected, account.Id, null, $"{network}: {account.DisplayName}", ct);
        return AccountDto.From(account);
    }
}
