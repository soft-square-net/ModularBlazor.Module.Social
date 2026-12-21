using soft.square.net.WebApi.Modules.Social.Core.Posts;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Networks;

/// <summary>Why a network call did not work, for the caller to decide what happens next.</summary>
public enum NetworkErrorKind
{
    /// <summary>The network refused the token or the account's right to post: stop, and ask the admin to connect again.</summary>
    Token,
    /// <summary>The network refused this one request (text, media or limits): retrying the same will fail again.</summary>
    Rejected,
    /// <summary>Too many requests: try later (<see cref="NetworkError.RetryAfter"/>).</summary>
    RateLimited,
    /// <summary>The network or the connection failed: trying again may work.</summary>
    Unavailable
}

/// <summary>A failed call. <see cref="Message"/> is for people and holds no token, URL with a token or response body.</summary>
public sealed record NetworkError(NetworkErrorKind Kind, string Message, TimeSpan? RetryAfter = null);

/// <summary>The answer of a network call: a value, or a <see cref="NetworkError"/>.</summary>
public sealed class NetworkOutcome<T>
{
    private NetworkOutcome(T? value, NetworkError? error) { Value = value; Error = error; }
    public T? Value { get; }
    public NetworkError? Error { get; }
    public bool Ok => Error is null;
    public static NetworkOutcome<T> Success(T value) => new(value, null);
    public static NetworkOutcome<T> Fail(NetworkErrorKind kind, string message, TimeSpan? retryAfter = null) => new(default, new NetworkError(kind, message, retryAfter));
}

/// <summary>
/// What a provider is given to connect an account: the credential the tenant admin has (a bot token; a Page access token)
/// and the target on the network (a channel id; a Page id). Plain values, handed over once and never kept by the provider.
/// </summary>
public sealed record ConnectRequest(string Credential, string Target);

/// <summary>The account the network confirmed: its id, its name, and what the use case should store as the token.</summary>
public sealed record ConnectedTarget(string ExternalId, string DisplayName);

/// <summary>
/// One post. <see cref="Text"/> is the teaser as plain text (no markup; the provider escapes it for its network);
/// <see cref="LinkUrl"/> is the story's full address; <see cref="ImageUrl"/> an optional public lead image.
/// </summary>
public sealed record PublishRequest(string Credential, string Target, string Text, string LinkUrl, string? ImageUrl, string? Culture, VideoPublish? Video = null);

/// <summary>
/// The video of a YouTube post: what the upload needs and the callbacks that keep a resumable upload resumable. The session
/// address (<see cref="ResumeSessionUri"/>) is a secret-like capability: never logged, never returned by an API.
/// </summary>
/// <param name="ResumeSessionUri">The session of an earlier, unfinished upload; null for a new one.</param>
/// <param name="SessionStarted">Called with the new session's address and the file's size, before the first byte goes.</param>
/// <param name="Progress">Called with the bytes YouTube has confirmed after each chunk.</param>
/// <param name="SessionLost">Called when YouTube no longer knows the session (it expires): the upload then starts again.</param>
public sealed record VideoPublish(string SourceRef, string Title, IReadOnlyList<string> Tags, VideoPrivacy Privacy, bool MadeForKids, string CategoryId, string? Language,
    string? ResumeSessionUri, Func<string, long, CancellationToken, Task>? SessionStarted = null, Func<long, CancellationToken, Task>? Progress = null,
    Func<CancellationToken, Task>? SessionLost = null);

/// <param name="ActualPrivacy">For a video: the privacy YouTube says it has now (it can be stricter than the one asked for).</param>
public sealed record PublishedItem(string ExternalId, string? Url, VideoPrivacy? ActualPrivacy = null);

public sealed record DeleteRequest(string Credential, string Target, string ExternalId);

/// <summary>What to read back about one post. <see cref="ExternalId"/> is what <see cref="PublishedItem"/> returned.</summary>
public sealed record StatsRequest(string Credential, string Target, string ExternalId);

/// <summary>The totals a network gives for a post. A count the network does not give is null (never 0).</summary>
public sealed record PostStats(long? Views, long? Likes, long? Shares, long? Comments);

/// <param name="Cursor">Where to continue (the network's own cursor), null for the newest.</param>
public sealed record CommentsRequest(string Credential, string Target, string ExternalId, string? Cursor, int Max);

/// <summary>One comment as the network gives it. <see cref="AuthorName"/> is the display name only (null when the network leaves it out).</summary>
public sealed record NetworkComment(string ExternalId, string? AuthorName, string Text, DateTimeOffset PostedAt, string? ParentExternalId = null);

public sealed record CommentBatch(IReadOnlyList<NetworkComment> Comments, string? NextCursor);

/// <summary>
/// A social network behind one interface (docs/providers.md). A provider holds no state and no secret: the use case
/// unprotects the token, hands it in for the one call, and never logs it. A provider turns every failure into a
/// <see cref="NetworkError"/> (it does not throw for an HTTP error) and keeps tokens out of its messages.
/// </summary>
public interface ISocialNetwork
{
    /// <summary>One of <c>SocialNetworkKeys</c>.</summary>
    string Key { get; }

    /// <summary>The most a post may hold on this network, measured by <see cref="Measure"/>.</summary>
    int Limit(bool withImage);

    /// <summary>How the network counts this post (not <c>string.Length</c>): what the user sees against <see cref="Limit"/>.</summary>
    int Measure(string text, string linkUrl);

    /// <summary>Checks the credential and the target and returns the account the network knows (Telegram: the bot is an admin of the channel).</summary>
    Task<NetworkOutcome<ConnectedTarget>> ConnectAsync(ConnectRequest request, CancellationToken ct);

    Task<NetworkOutcome<PublishedItem>> PublishAsync(PublishRequest request, CancellationToken ct);

    Task<NetworkOutcome<bool>> DeleteAsync(DeleteRequest request, CancellationToken ct);

    /// <summary>True when the network replaces the credential every time it is used (X): calls on one account must then run one at a time.</summary>
    bool RotatesCredential => false;

    /// <summary>Why a post with this image can never be sent here (null: it can). Lets rules skip it up front instead of leaving a draft that fails.</summary>
    string? CannotPostReason(string? imageUrl) => null;

    /// <summary>Whether the network lets the module read a post's numbers back (optional; false by default).</summary>
    bool SupportsStats => false;

    /// <summary>Whether it lets the module read a post's comments (read only; there is no reply anywhere in this module).</summary>
    bool SupportsComments => false;

    /// <summary>The post's numbers. Optional: a provider that cannot says so by <see cref="SupportsStats"/> and the default answer is a rejection.</summary>
    Task<NetworkOutcome<PostStats>> ReadStatsAsync(StatsRequest request, CancellationToken ct) =>
        Task.FromResult(NetworkOutcome<PostStats>.Fail(NetworkErrorKind.Rejected, "This network gives no numbers for a post."));

    /// <summary>One page of the post's comments, newest first. Optional, like <see cref="ReadStatsAsync"/>.</summary>
    Task<NetworkOutcome<CommentBatch>> ReadCommentsAsync(CommentsRequest request, CancellationToken ct) =>
        Task.FromResult(NetworkOutcome<CommentBatch>.Fail(NetworkErrorKind.Rejected, "This network gives no comments."));
}

/// <summary>The providers installed, by key.</summary>
public sealed class SocialNetworks(IEnumerable<ISocialNetwork> providers)
{
    private readonly Dictionary<string, ISocialNetwork> _byKey = providers.ToDictionary(p => p.Key, StringComparer.Ordinal);
    public ISocialNetwork? Get(string key) => _byKey.GetValueOrDefault(key);
    public IReadOnlyCollection<string> Keys => _byKey.Keys;
}
