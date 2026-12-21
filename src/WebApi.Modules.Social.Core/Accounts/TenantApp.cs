namespace soft.square.net.WebApi.Modules.Social.Core.Accounts;

/// <summary>
/// The tenant's own app for a network (bring your own app): its client id and a reference to its client secret in the vault. The secret is write-only:
/// it is never read back, returned or logged. An account connected through it keeps working only with it (<see cref="SocialAccount.OwnApp"/>), and the
/// tenant, not the platform, answers for the app's review and terms.
/// </summary>
public sealed class TenantApp : AggregateRoot<Guid>, ITenantOwned
{
    public const int ClientIdLength = 200;
    public const int SecretRefLength = 200;

    private TenantApp() { } // EF Core

    public string TenantId { get; set; } = "";
    public string Network { get; private set; } = "";
    public string ClientId { get; private set; } = "";
    public string SecretRef { get; private set; } = "";
    public string SetBy { get; private set; } = "";
    public DateTimeOffset SetAt { get; private set; }
    public int Version { get; private set; }

    public static TenantApp Create(Guid id, string network, string clientId, string secretRef, string by, DateTimeOffset now)
    {
        if (!SocialNetworkKeys.TakesOwnApp(network)) throw new DomainException($"The network '{network}' does not take your own app.");
        return new TenantApp { Id = id, Network = network, ClientId = Check(clientId), SecretRef = secretRef, SetBy = by, SetAt = now };
    }

    /// <summary>A new id and secret for the same network. Returns the replaced secret reference, to forget.</summary>
    public string Replace(string clientId, string secretRef, string by, DateTimeOffset now)
    {
        var old = SecretRef;
        ClientId = Check(clientId); SecretRef = secretRef; SetBy = by; SetAt = now; Version++;
        return old;
    }

    private static string Check(string clientId) =>
        string.IsNullOrWhiteSpace(clientId) || clientId.Trim().Length > ClientIdLength ? throw new DomainException("The app's client id is needed.") : clientId.Trim();
}

public sealed class TenantAppByNetworkSpec : SingleResultSpecification<TenantApp>
{
    public TenantAppByNetworkSpec(string network) => Query.Where(a => a.Network == network);
}

public sealed class TenantAppsSpec : Specification<TenantApp>
{
    public TenantAppsSpec() => Query.AsNoTracking().OrderBy(a => a.Network);
}
