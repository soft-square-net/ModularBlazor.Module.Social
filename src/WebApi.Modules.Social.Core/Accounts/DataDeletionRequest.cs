using System.Security.Cryptography;
using System.Text;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Stats;

namespace soft.square.net.WebApi.Modules.Social.Core.Accounts;

public enum DeletionStatus
{
    /// <summary>Received and signed correctly; the removal has not run yet.</summary>
    Pending = 0,
    /// <summary>Done: every account of the person was disconnected and its stored data deleted.</summary>
    Completed = 1,
    /// <summary>The removal failed and will be tried again.</summary>
    Failed = 2
}

/// <summary>
/// A person's request, through a network's data-deletion callback (Meta's), to delete what this platform holds about them. It is looked up
/// by its <see cref="Code"/>, which the person is given with the status address, so the code is random and unguessable. The network's user id
/// is kept only until the removal is done (then forgotten); the row keeps a hash of it (so a repeated callback is recognised), the counts and
/// the dates, never a name, a token or a text.
/// </summary>
public sealed class DataDeletionRequest : AggregateRoot<Guid>, ITenantOwned
{
    public const int CodeLength = 32;
    public const int NetworkLength = 20;
    public const int ErrorLength = 300;

    private DataDeletionRequest() { } // EF Core

    public string TenantId { get; set; } = "";
    public string Code { get; private set; } = "";
    /// <summary>The network whose callback it came through (<see cref="SocialNetworkKeys.Facebook"/>: Meta, which also covers Instagram).</summary>
    public string Network { get; private set; } = "";
    /// <summary>SHA-256 (hex) of the network's user id.</summary>
    public string UserHash { get; private set; } = "";
    /// <summary>The network's user id; null once the removal is done.</summary>
    public string? PlatformUserId { get; private set; }
    public DeletionStatus Status { get; private set; }
    public DateTimeOffset RequestedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public int AccountsRemoved { get; private set; }
    public int CommentsDeleted { get; private set; }
    public int Attempts { get; private set; }
    public string? LastError { get; private set; }
    public int Version { get; private set; }

    public static string Hash(string network, string platformUserId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(network + ":" + platformUserId))).ToLowerInvariant();

    /// <summary>A fresh unguessable code: 128 random bits, 32 hex digits.</summary>
    public static string NewCode() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    public static DataDeletionRequest Receive(Guid id, string code, string network, string platformUserId, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(platformUserId) || platformUserId.Length > SocialAccount.PlatformUserIdLength) throw new DomainException("The user id is not valid.");
        if (code.Length != CodeLength) throw new DomainException("The confirmation code is not valid.");
        return new DataDeletionRequest { Id = id, Code = code, Network = network, UserHash = Hash(network, platformUserId.Trim()), PlatformUserId = platformUserId.Trim(), Status = DeletionStatus.Pending, RequestedAt = now };
    }

    public void Complete(int accounts, int comments, DateTimeOffset now)
    {
        Status = DeletionStatus.Completed; CompletedAt = now; AccountsRemoved = accounts; CommentsDeleted = comments;
        PlatformUserId = null; LastError = null; Attempts++; Version++;
    }

    public void Fail(string error)
    {
        Status = DeletionStatus.Failed; Attempts++; Version++;
        LastError = error.Length <= ErrorLength ? error : error[..ErrorLength];
    }

    public bool Due => Status != DeletionStatus.Completed;
}

public sealed class DeletionByCodeSpec : SingleResultSpecification<DataDeletionRequest>
{
    public DeletionByCodeSpec(string code, bool tracked = false)
    {
        Query.Where(r => r.Code == code);
        if (!tracked) Query.AsNoTracking();
    }
}

/// <summary>The open request of this person on this network (a callback sent twice answers with the same code).</summary>
public sealed class OpenDeletionOfUserSpec : SingleResultSpecification<DataDeletionRequest>
{
    public OpenDeletionOfUserSpec(string network, string userHash) =>
        Query.Where(r => r.Network == network && r.UserHash == userHash && r.Status != DeletionStatus.Completed);
}

/// <summary>Requests still to carry out (tracked), oldest first.</summary>
public sealed class DueDeletionsSpec : Specification<DataDeletionRequest>
{
    public DueDeletionsSpec(int take) => Query.Where(r => r.Status != DeletionStatus.Completed).OrderBy(r => r.RequestedAt).Take(take);
}

/// <summary>The accounts (tracked) that the network's user connected through the platform's app.</summary>
public sealed class AccountsOfPlatformUserSpec : Specification<SocialAccount>
{
    public AccountsOfPlatformUserSpec(IReadOnlyCollection<string> networks, string platformUserId) =>
        Query.Where(a => a.PlatformUserId == platformUserId && networks.Contains(a.Network) && !a.OwnApp);
}

/// <summary>The accounts (tracked) of a person that a network names by the id it gave the account (TikTok's open id is the account's own external id). Platform app only.</summary>
public sealed class AccountsOfExternalUserSpec : Specification<SocialAccount>
{
    public AccountsOfExternalUserSpec(IReadOnlyCollection<string> networks, string externalId) =>
        Query.Where(a => a.ExternalId == externalId && networks.Contains(a.Network) && !a.OwnApp);
}

public sealed class PostsOfAccountSpec : Specification<SocialPost>
{
    public PostsOfAccountSpec(Guid accountId) => Query.Where(p => p.AccountId == accountId).AsNoTracking();
}

public sealed class CommentsToEraseSpec : Specification<SocialComment>
{
    public CommentsToEraseSpec(IReadOnlyCollection<Guid> postIds) => Query.Where(c => postIds.Contains(c.PostId));
}

public sealed class MetricsToEraseSpec : Specification<SocialMetric>
{
    public MetricsToEraseSpec(IReadOnlyCollection<Guid> postIds) => Query.Where(m => postIds.Contains(m.PostId));
}
