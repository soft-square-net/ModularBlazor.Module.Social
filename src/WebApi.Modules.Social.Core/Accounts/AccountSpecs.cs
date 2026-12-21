namespace soft.square.net.WebApi.Modules.Social.Core.Accounts;

/// <summary>One account, tracked.</summary>
public sealed class AccountByIdSpec : SingleResultSpecification<SocialAccount>
{
    public AccountByIdSpec(Guid id) => Query.Where(a => a.Id == id);
}

/// <summary>The tenant's account of a network with this external id (tracked), disconnected or not.</summary>
public sealed class AccountByExternalIdSpec : SingleResultSpecification<SocialAccount>
{
    public AccountByExternalIdSpec(string network, string externalId) =>
        Query.Where(a => a.Network == network && a.ExternalId == externalId);
}

/// <summary>Every account that is not disconnected, then the disconnected ones, by network and name; untracked.</summary>
public sealed class AccountsListSpec : Specification<SocialAccount>
{
    public AccountsListSpec(bool includeDisconnected = true)
    {
        if (!includeDisconnected) Query.Where(a => a.Status != AccountStatus.Disconnected);
        Query.OrderBy(a => a.Status == AccountStatus.Disconnected).ThenBy(a => a.Network).ThenBy(a => a.DisplayName).AsNoTracking();
    }
}
