namespace soft.square.net.WebApi.Modules.Social.Core.Accounts;

/// <summary>
/// One OAuth sign-in in progress (Facebook): the random <see cref="State"/> sent to the network and back, who started it,
/// and the PKCE verifier and, after the code exchange, the user token, both kept protected (write-only, like every secret).
/// Used once and short-lived; the callback checks the tenant and the user against it.
/// </summary>
public sealed class OAuthState : AggregateRoot<Guid>, ITenantOwned
{
    public const int StateLength = 64;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private OAuthState() { } // EF Core

    public string TenantId { get; set; } = "";
    public string State { get; private set; } = "";
    public string Network { get; private set; } = "";
    public string UserId { get; private set; } = "";
    public string VerifierRef { get; private set; } = "";
    public string? UserTokenRef { get; private set; }
    /// <summary>The sign-in goes through the tenant's own app.</summary>
    public bool OwnApp { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? ConsumedAt { get; private set; }

    public static OAuthState Start(Guid id, string state, string network, string userId, string verifierRef, DateTimeOffset now, bool ownApp = false) =>
        new() { Id = id, State = state, Network = network, UserId = userId, VerifierRef = verifierRef, CreatedAt = now, ExpiresAt = now + Lifetime, OwnApp = ownApp };

    public bool IsUsable(string userId, DateTimeOffset now) =>
        ConsumedAt is null && now < ExpiresAt && string.Equals(UserId, userId, StringComparison.Ordinal);

    /// <summary>The code is exchanged (single use): keeps the user token for choosing the page.</summary>
    public void CodeUsed(string userTokenRef) => UserTokenRef = userTokenRef;

    public void Consume(DateTimeOffset now) => ConsumedAt = now;
}

public sealed class OAuthStateSpec : SingleResultSpecification<OAuthState>
{
    public OAuthStateSpec(string state) => Query.Where(s => s.State == state);
}
