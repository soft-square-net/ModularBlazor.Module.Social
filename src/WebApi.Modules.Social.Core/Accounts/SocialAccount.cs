namespace soft.square.net.WebApi.Modules.Social.Core.Accounts;

/// <summary>Where a connected account stands.</summary>
public enum AccountStatus
{
    /// <summary>Connected: posts can go out.</summary>
    Connected = 0,
    /// <summary>The network refused the stored token or permission: the admin has to connect it again.</summary>
    NeedsReconnect = 1,
    /// <summary>Disconnected by an admin: the stored secret is gone; the row stays for the history of its posts.</summary>
    Disconnected = 2
}

/// <summary>
/// A tenant's account on a network: a Telegram channel (with its bot) or a Facebook Page. The token is
/// <em>write-only</em>: <see cref="SecretRef"/> is what <c>ISecretVault</c> returned (the token protected for this tenant,
/// purpose and account, or a reference into a vault), never the token. Nothing returns or logs it.
/// <para>Who may post: <see cref="PosterIds"/> empty means every holder of <c>social.publish</c>; otherwise only the listed
/// users (units and sections come with the rules in a later phase).</para>
/// </summary>
public sealed class SocialAccount : AggregateRoot<Guid>, ITenantOwned
{
    public const int NetworkLength = 20;
    public const int ExternalIdLength = 200;
    public const int DisplayNameLength = 200;
    public const int SecretRefLength = 4000;
    public const int PostersLength = 4000;
    public const int UserIdLength = 128;
    public const int ErrorLength = 500;
    public const int PlatformUserIdLength = 200;

    private SocialAccount() { } // EF Core

    public string TenantId { get; set; } = "";
    public string Network { get; private set; } = "";
    /// <summary>The network's id of the account: the Telegram channel id, the Facebook Page id.</summary>
    public string ExternalId { get; private set; } = "";
    public string DisplayName { get; private set; } = "";
    public AccountStatus Status { get; private set; }
    /// <summary>What the vault returned for the token; null once disconnected. Never shown.</summary>
    public string? SecretRef { get; private set; }
    /// <summary>User ids (comma separated) who may post to it; empty: every holder of social.publish.</summary>
    public string PosterIds { get; private set; } = "";
    public string ConnectedBy { get; private set; } = "";
    public DateTimeOffset ConnectedAt { get; private set; }
    public DateTimeOffset? DisconnectedAt { get; private set; }
    public string? LastError { get; private set; }
    /// <summary>The account was connected through the tenant's own app (<see cref="TenantApp"/>), not the platform's: its token only works with that app.</summary>
    public bool OwnApp { get; private set; }
    /// <summary>
    /// The network's id of the <em>person who signed in</em> to connect it, as the platform's app sees it (Meta's app-scoped user id), so that
    /// the network's data-deletion callback, which names that person, finds this account. Null for accounts connected before it was kept, through the
    /// tenant's own app, or on a network without such a callback. Cleared when the person's data is deleted.
    /// </summary>
    public string? PlatformUserId { get; private set; }
    public int Version { get; private set; }

    public bool HasSecret => !string.IsNullOrEmpty(SecretRef);

    public IReadOnlyList<string> Posters => PosterIds.Length == 0 ? [] : PosterIds.Split(',', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>A new account. <paramref name="id"/> is chosen first, because the secret's scope names it.</summary>
    public static SocialAccount Connect(Guid id, string network, string externalId, string displayName, string secretRef, string by, DateTimeOffset now, bool ownApp = false, string? platformUserId = null)
    {
        if (!SocialNetworkKeys.IsKnown(network)) throw new DomainException($"Unknown network '{network}'.");
        if (string.IsNullOrWhiteSpace(externalId) || externalId.Length > ExternalIdLength) throw new DomainException("An account needs its id on the network.");
        if (string.IsNullOrWhiteSpace(secretRef)) throw new DomainException("An account needs its stored token.");
        if (string.IsNullOrWhiteSpace(by)) throw new DomainException("An account needs who connected it.");
        return new SocialAccount
        {
            Id = id, Network = network, ExternalId = externalId.Trim(), DisplayName = Clip(displayName, externalId),
            SecretRef = secretRef, Status = AccountStatus.Connected, ConnectedBy = by, ConnectedAt = now, OwnApp = ownApp, PlatformUserId = Person(platformUserId)
        };
    }

    /// <summary>The network issued a new credential in place of the stored one (X rotates its refresh token on every use). Returns the replaced reference, to forget.</summary>
    public string? RotateSecret(string secretRef)
    {
        if (string.IsNullOrWhiteSpace(secretRef)) throw new DomainException("An account needs its stored token.");
        var old = SecretRef;
        SecretRef = secretRef;
        Version++;
        return old;
    }

    /// <summary>Connects the same account again (a new token): back to Connected. Returns the replaced reference, to forget.</summary>
    public string? Reconnect(string displayName, string secretRef, string by, DateTimeOffset now, bool ownApp = false, string? platformUserId = null)
    {
        if (string.IsNullOrWhiteSpace(secretRef)) throw new DomainException("An account needs its stored token.");
        var old = SecretRef;
        DisplayName = Clip(displayName, ExternalId);
        SecretRef = secretRef;
        Status = AccountStatus.Connected;
        ConnectedBy = by;
        ConnectedAt = now;
        OwnApp = ownApp;
        if (Person(platformUserId) is { } person) PlatformUserId = person; // a sign-in that could not name the person keeps the one known
        DisconnectedAt = null;
        LastError = null;
        Version++;
        return old;
    }

    /// <summary>Disconnects it: the secret reference is dropped (returned, so the caller forgets the secret in the vault).</summary>
    public string? Disconnect(DateTimeOffset now)
    {
        var old = SecretRef;
        SecretRef = null;
        Status = AccountStatus.Disconnected;
        DisconnectedAt = now;
        Version++;
        return old;
    }

    /// <summary>
    /// The person asked the network to delete what this platform holds about them: disconnects the account (returns the secret reference, to forget)
    /// and forgets who the person was. The row stays for the history of its posts, which are the tenant's.
    /// </summary>
    public string? EraseForDeletion(DateTimeOffset now)
    {
        var reference = Status == AccountStatus.Disconnected ? null : Disconnect(now);
        PlatformUserId = null;
        LastError = null;
        Version++;
        return reference;
    }

    private static string? Person(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().Length <= PlatformUserIdLength ? value.Trim() : throw new DomainException("The network's user id is too long.");

    public void MarkNeedsReconnect(string error)
    {
        if (Status == AccountStatus.Disconnected) return;
        Status = AccountStatus.NeedsReconnect;
        LastError = Clip(error, "");
        Version++;
    }

    public void SetPosters(IEnumerable<string> userIds)
    {
        var ids = userIds.Select(i => i.Trim()).Where(i => i.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Any(i => i.Contains(',') || i.Length > UserIdLength)) throw new DomainException("A user id is not valid.");
        var joined = string.Join(',', ids);
        if (joined.Length > PostersLength) throw new DomainException("Too many users.");
        PosterIds = joined;
        Version++;
    }

    /// <summary>Whether the user may post here (the account's list; empty: anyone who holds social.publish).</summary>
    public bool MayPost(string? userId) => Posters.Count == 0 || (userId is not null && Posters.Contains(userId, StringComparer.Ordinal));

    /// <summary>Posts can go out: connected and a token on file.</summary>
    public bool CanPublish => Status == AccountStatus.Connected && HasSecret;

    private static string Clip(string? text, string fallback)
    {
        var t = string.IsNullOrWhiteSpace(text) ? fallback : text.Trim();
        return t.Length <= DisplayNameLength ? t : t[..DisplayNameLength];
    }
}
