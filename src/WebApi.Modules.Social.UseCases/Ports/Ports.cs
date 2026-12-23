using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Social.Core.Posts;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Ports;

/// <summary>A published story, as readers get it (Content's public read; nothing of a draft).</summary>
/// <param name="Revision">When the live version was published (unix seconds): changes with every new live version, so the idempotency key is per version.</param>
/// <param name="Languages">The languages it is translated into; its own (<see cref="OriginalLanguage"/>) is not among them.</param>
/// <param name="Path">The story's site path in <see cref="Culture"/> (canonical, else the permalink).</param>
public sealed record PublishedStory(string PublicId, string Title, string Revision, string Culture, IReadOnlyList<string> Languages, string Path, string? ImageUrl, string OriginalLanguage = "");

/// <summary>A published tournament as readers get it: its name and the names of its teams, by team id, in one language.</summary>
public sealed record PublishedTournament(int Id, string Name, IReadOnlyDictionary<int, string> Teams);

/// <summary>Reads a tournament through Tournament's anonymous public API (<c>GET /api/tournament/public/tournaments/{id}?lang=</c>).</summary>
public interface IPublishedTournamentSource
{
    /// <summary>The tournament, or null when it is not published (404) or the language is not one it knows (400).</summary>
    Task<PublishedTournament?> GetAsync(int tournamentId, string culture, CancellationToken ct);
}

/// <summary>Reads a story through Content's public API (<c>GET /api/content/public/{publicId}?culture=</c>).</summary>
public interface IPublishedStorySource
{
    /// <summary>The story, or null when it is not published (404, 410).</summary>
    Task<PublishedStory?> GetAsync(string publicId, string? culture, CancellationToken ct);
}

/// <summary>
/// What Social needs of the tenant's legal entity, as a status (the Connect gate and the Settings page). The real source is
/// Organization's <c>ILegalEntityReader</c> (Organization.Contracts): <c>OrganizationLegalEntityStatusReader</c> maps its
/// <c>LegalEntityDto</c> and <c>LegalEntityCompleteness</c> onto <see cref="LegalEntityStatus"/>; a stub answers for tests and for
/// development without Organization (<c>Social:LegalEntity:Source=stub</c>).
/// </summary>
public interface ILegalEntityStatusReader
{
    Task<LegalEntityStatus> GetStatusAsync(CancellationToken ct);
}

/// <param name="IsComplete">The fields the networks' reviews need are filled in (the Connect buttons are gated by it).</param>
/// <param name="MissingFields">Organization's field names (<c>LegalEntityFields</c>): LegalName, DisplayName, RegistrationNumber,
/// CountryCode, Address, Domains, ResponsiblePerson, ContactEmail (and <c>Signer</c> in <c>PlatformAppsMissing</c>); or <c>Organization</c> when its record cannot be read.</param>
/// <param name="PrimaryDomain">The domain flagged primary in Organization's domains list; the platform-level privacy, terms and
/// data-deletion pages are hosted on it.</param>
public sealed record LegalEntityStatus(bool IsComplete, IReadOnlyList<string> MissingFields, string? LegalNameAr = null, string? LegalNameEn = null,
    string? ContactMailbox = null, string? PrivacyPolicyUrl = null, string? TermsUrl = null, string? DataDeletionUrl = null,
    string? PrimaryDomain = null, SignerInfo? Signer = null, IReadOnlyList<string>? PlatformAppsMissing = null)
{
    /// <summary>What a tenant that owns platform apps (Facebook) is missing: the plain list plus <c>Signer</c>. Without a separate list, the plain one.</summary>
    public IReadOnlyList<string> MissingForPlatformApps => PlatformAppsMissing ?? MissingFields;

    public bool PlatformAppsComplete => MissingForPlatformApps.Count == 0;
}

/// <summary>The person who signs the platform apps' developer terms: the head of the owning organization's Development unit, as Organization names it (never typed here).</summary>
/// <param name="UnitRule">How Organization found the unit: <c>chosen</c>, <c>category</c> or <c>name</c>.</param>
public sealed record SignerInfo(string DisplayName, string? PositionTitleEn, string? PositionTitleAr, string UnitNameEn, string UnitNameAr, string UnitRule);

/// <summary>The Facebook sign-in's three calls (Infrastructure implements them over the Graph API).</summary>
public interface IFacebookOAuth
{
    string BuildAuthorizeUrl(string state, string codeChallenge);
    /// <summary>Exchanges the code (with the PKCE verifier) for a long-lived user token.</summary>
    Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct);
    /// <summary>The Pages the user manages, with their own tokens (kept on the server).</summary>
    Task<NetworkOutcome<IReadOnlyList<FacebookPage>>> ListPagesAsync(string userToken, CancellationToken ct);
    /// <summary>The signed-in person's id in the platform's Meta app (app-scoped), the one Meta's data-deletion callback names.</summary>
    Task<NetworkOutcome<string>> GetUserIdAsync(string userToken, CancellationToken ct);
}

public sealed record FacebookPage(string Id, string Name, string AccessToken);

/// <summary>
/// Revokes a token at its network when the account is disconnected. Only the networks with a documented revoke endpoint are <see cref="Supports"/>ed (X, LinkedIn, TikTok,
/// Google/YouTube); for the others (Telegram, Meta) the token is just forgotten here. The token is handed in for the one call and never logged.
/// </summary>
public interface ITokenRevoker
{
    bool Supports(string network);
    /// <summary>
    /// Success when the network revoked it or no longer knows it (it was already revoked: nothing is left to do). A <see cref="NetworkErrorKind.Unavailable"/> or
    /// <see cref="NetworkErrorKind.RateLimited"/> error is worth trying again; <see cref="NetworkErrorKind.Rejected"/> is not.
    /// </summary>
    Task<NetworkOutcome<bool>> RevokeAsync(string network, string token, bool ownApp, CancellationToken ct);
}

/// <summary>The Google sign-in's server side for a YouTube channel (Infrastructure implements it over Google's OAuth endpoints).</summary>
public interface IYouTubeOAuth
{
    string BuildAuthorizeUrl(string state, string codeChallenge, string? clientId = null);
    /// <summary>Exchanges the code (with the PKCE verifier) for a <em>refresh</em> token, which is what the module keeps (access tokens are short-lived and never stored).</summary>
    Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct);
}

/// <summary>The X sign-in's server side (OAuth 2.0 with PKCE; the module keeps the refresh token).</summary>
/// <summary>
/// One call at a time per account for networks that rotate the credential (X): a lease kept in the database, so it holds across replicas.
/// <see cref="ClaimAsync"/> waits for the holder, then reloads the account (its newest token reference) and returns the lease; null when it is still busy after the wait.
/// </summary>
public interface IAccountLeases
{
    Task<IAsyncDisposable?> ClaimAsync(Core.Accounts.SocialAccount account, TimeSpan lease, TimeSpan wait, CancellationToken ct);
}

/// <summary>Counts usage against a limit in one atomic step (so replicas cannot both pass the cap) and gives it back.</summary>
public interface IUsageCounter
{
    Task<bool> TryAddAsync(string network, string period, long units, long limit, CancellationToken ct);
    Task RemoveAsync(string network, string period, long units, CancellationToken ct);
}

/// <summary>The OAuth app a call uses: the platform's (from the settings) or the tenant's own. The secret is for the one call and is never logged or returned.</summary>
public sealed record AppCredential(string ClientId, string ClientSecret, bool TenantOwned);

/// <summary>Which app the calls of this request use (set from the account being used, before a provider is called); one per request scope, like <see cref="Accounts.CredentialRotation"/>.</summary>
public sealed class AppSelection
{
    public bool Own { get; private set; }
    public void Use(bool own) => Own = own;
}

public interface IAppCredentials
{
    /// <summary>The credentials for the network under the current <see cref="AppSelection"/>; null when there are none (not set up, or no own app registered).</summary>
    Task<AppCredential?> ResolveAsync(string network, CancellationToken ct);
}

public sealed record LinkedInOrganization(string Id, string Name);

/// <summary>The LinkedIn sign-in's server side (authorization code; the module keeps the refresh token).</summary>
public interface ILinkedInOAuth
{
    Task<string?> BuildAuthorizeUrlAsync(string state, CancellationToken ct);
    /// <summary>Exchanges the code for a <em>refresh</em> token (LinkedIn gives one only to approved apps).</summary>
    Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, CancellationToken ct);
}

public interface ILinkedInClient
{
    /// <summary>The organizations (company Pages) the member administers.</summary>
    Task<NetworkOutcome<IReadOnlyList<LinkedInOrganization>>> ListOrganizationsAsync(string refreshToken, CancellationToken ct);
    /// <summary>Posts the text with the link as an article to the organization; returns the post's URN.</summary>
    Task<NetworkOutcome<string>> PostAsync(string refreshToken, string organizationId, string text, string linkUrl, string title, CancellationToken ct);
    Task<NetworkOutcome<bool>> DeleteAsync(string refreshToken, string postUrn, CancellationToken ct);
}

public sealed record TikTokUser(string OpenId, string DisplayName);

public interface ITikTokOAuth
{
    Task<string?> BuildAuthorizeUrlAsync(string state, string codeChallenge, CancellationToken ct);
    Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct);
}

/// <summary>One TikTok video post: <see cref="Private"/> is what is asked; TikTok decides what is allowed (see <see cref="TikTokPosted"/>).</summary>
public sealed record TikTokPost(string RefreshToken, string Caption, bool Private, Func<long, CancellationToken, Task<NetworkOutcome<VideoFile>>> OpenAt,
    Func<long, CancellationToken, Task>? Progress = null);

public sealed record TikTokPosted(string PublishId, string? PostId, string? Url, bool ForcedPrivate);

public interface ITikTokClient
{
    Task<NetworkOutcome<TikTokUser>> GetUserAsync(string refreshToken, CancellationToken ct);
    Task<NetworkOutcome<TikTokPosted>> PostVideoAsync(TikTokPost post, CancellationToken ct);
}

public interface IXOAuth
{
    string BuildAuthorizeUrl(string state, string codeChallenge, string? clientId = null);
    /// <summary>Exchanges the code for a <em>refresh</em> token (needs the offline.access scope).</summary>
    Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct);
}

public sealed record XUser(string Id, string Username, string? Name);

/// <param name="Image">Opens the picture to attach (null: a post without one).</param>
public sealed record XPost(string RefreshToken, string Text, Func<CancellationToken, Task<NetworkOutcome<VideoFile>>>? Image);

/// <summary>
/// X's API v2 as the module needs it, behind one port. A refresh token goes in; X <b>rotates</b> it on every use, so the client reports the new one through
/// <see cref="CredentialRotation"/> and the caller saves it (see <see cref="AccountCredentials"/>).
/// </summary>
public interface IXClient
{
    Task<NetworkOutcome<XUser>> GetMeAsync(string refreshToken, CancellationToken ct);
    /// <summary>Posts (with the picture uploaded first, when there is one) and returns the post's id.</summary>
    Task<NetworkOutcome<string>> PostAsync(XPost post, CancellationToken ct);
    Task<NetworkOutcome<bool>> DeleteAsync(string refreshToken, string postId, CancellationToken ct);
    /// <summary>The post's public metrics (impressions, likes, reposts + quotes, replies).</summary>
    Task<NetworkOutcome<PostStats>> GetStatsAsync(string refreshToken, string postId, CancellationToken ct);
}

/// <summary>An Instagram professional account found through a Facebook Page, with the Page's token (kept on the server).</summary>
public sealed record InstagramAccountInfo(string Id, string Username, string PageId, string PageName, string PageAccessToken);

/// <summary>The Meta business login for Instagram (the same Meta app as Facebook's, the Instagram permissions).</summary>
public interface IInstagramOAuth
{
    string BuildAuthorizeUrl(string state, string codeChallenge);
    Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct);
    /// <summary>The Instagram professional accounts linked to the Pages the user manages.</summary>
    Task<NetworkOutcome<IReadOnlyList<InstagramAccountInfo>>> ListAccountsAsync(string userToken, CancellationToken ct);
    /// <summary>The signed-in person's id in the platform's Meta app (the same app as Facebook's), the one Meta's data-deletion callback names.</summary>
    Task<NetworkOutcome<string>> GetUserIdAsync(string userToken, CancellationToken ct);
}

/// <summary>Instagram's content publishing and reading over the Graph API, behind one port. The token is the linked Page's.</summary>
public interface IInstagramClient
{
    Task<NetworkOutcome<ConnectedTarget>> GetAccountAsync(string token, string igUserId, CancellationToken ct);
    /// <summary>Two steps: makes a media container for the public image address, waits until Meta has it ready, then publishes it. Returns the media id and its permalink.</summary>
    Task<NetworkOutcome<PublishedItem>> PublishImageAsync(string token, string igUserId, string imageUrl, string caption, CancellationToken ct);
    Task<NetworkOutcome<PostStats>> GetStatsAsync(string token, string mediaId, CancellationToken ct);
    Task<NetworkOutcome<CommentBatch>> ListCommentsAsync(string token, string mediaId, string? cursor, int max, CancellationToken ct);
}

public sealed record YouTubeChannel(string Id, string Title);

/// <summary>A file to upload, opened at a position. Disposing closes the stream.</summary>
public sealed class VideoFile(Stream content, long length, string contentType) : IAsyncDisposable
{
    /// <summary>The file from the requested position on.</summary>
    public Stream Content { get; } = content;
    /// <summary>The whole file's size in bytes (not what is left).</summary>
    public long Length { get; } = length;
    public string ContentType { get; } = contentType;
    public ValueTask DisposeAsync() => Content.DisposeAsync();
}

/// <summary>Opens the file a video is made from (the platform's Media or Storage serves it at an address).</summary>
public interface IVideoSource
{
    Task<NetworkOutcome<VideoFile>> OpenAsync(string sourceRef, long offset, CancellationToken ct);
}

/// <param name="Description">The full description YouTube gets (the post's text and the story's link).</param>
/// <param name="OpenAt">Opens the file at a byte offset; the client calls it at 0 to learn the size, and again at the offset YouTube confirmed when it resumes.</param>
public sealed record YouTubeUpload(string RefreshToken, VideoPublish Video, string Description, Func<long, CancellationToken, Task<NetworkOutcome<VideoFile>>> OpenAt);

public sealed record YouTubeUploaded(string VideoId, VideoPrivacy Privacy);

/// <summary>
/// YouTube's Data API v3 as the module needs it, behind one port (the only code that talks to Google is its Infrastructure
/// implementation). A refresh token goes in; the client turns it into a short-lived access token for the call and never keeps it.
/// </summary>
public interface IYouTubeClient
{
    /// <summary>The channel the token belongs to (channels.list mine=true).</summary>
    Task<NetworkOutcome<YouTubeChannel>> GetChannelAsync(string refreshToken, CancellationToken ct);

    /// <summary>
    /// A resumable upload (videos.insert, uploadType=resumable): starts a session (or resumes <c>Video.ResumeSessionUri</c> from the
    /// offset YouTube confirms), sends the file in chunks, reports the session and the progress through the callbacks, and returns
    /// the video's id and the privacy YouTube gave it.
    /// </summary>
    Task<NetworkOutcome<YouTubeUploaded>> UploadAsync(YouTubeUpload upload, CancellationToken ct);

    Task<NetworkOutcome<bool>> DeleteAsync(string refreshToken, string videoId, CancellationToken ct);

    /// <summary>The video's counts (videos.list part=statistics). YouTube has no share count: <c>Shares</c> is null.</summary>
    Task<NetworkOutcome<PostStats>> GetStatsAsync(string refreshToken, string videoId, CancellationToken ct);

    /// <summary>One page of top-level comments, newest first (commentThreads.list).</summary>
    Task<NetworkOutcome<CommentBatch>> ListCommentsAsync(string refreshToken, string videoId, string? cursor, int max, CancellationToken ct);
}

/// <summary>
/// The tenant's secrets: tokens go through the platform's <see cref="ISecretVault"/> (protected for this tenant, purpose and
/// subject), and only the returned reference is saved. Write-only: <see cref="RevealAsync"/> is for the one network call.
/// </summary>
public sealed class SocialSecrets(ISecretVault vault, ITenantContext tenant)
{
    public const string TokenPurpose = "soft.square.net.Social.AccountTokens.v1";
    /// <summary>A tenant's own app secret (bring your own app).</summary>
    public const string AppPurpose = "soft.square.net.Social.TenantApps.v1";
    public const string OAuthPurpose = "soft.square.net.Social.OAuthState.v1";
    /// <summary>A resumable upload's session address (an address that lets whoever holds it continue the upload).</summary>
    public const string UploadPurpose = "soft.square.net.Social.VideoUploads.v1";

    private SecretScope Scope(string purpose, Guid subject) =>
        new(purpose, tenant.Tenant?.Id ?? throw new InvalidOperationException("No tenant."), subject.ToString("N"));

    public Task<string> StoreTokenAsync(Guid accountId, string token, CancellationToken ct) => vault.StoreAsync(Scope(TokenPurpose, accountId), token, ct);
    public Task<string> RevealTokenAsync(Guid accountId, string reference, CancellationToken ct) => vault.RevealAsync(Scope(TokenPurpose, accountId), reference, ct);
    public Task ForgetTokenAsync(Guid accountId, string reference, CancellationToken ct) => vault.DeleteAsync(Scope(TokenPurpose, accountId), reference, ct);

    public Task<string> StoreUploadAsync(Guid postId, string sessionUri, CancellationToken ct) => vault.StoreAsync(Scope(UploadPurpose, postId), sessionUri, ct);
    public Task<string> RevealUploadAsync(Guid postId, string reference, CancellationToken ct) => vault.RevealAsync(Scope(UploadPurpose, postId), reference, ct);
    public Task ForgetUploadAsync(Guid postId, string reference, CancellationToken ct) => vault.DeleteAsync(Scope(UploadPurpose, postId), reference, ct);

    public Task<string> StoreAppSecretAsync(Guid appId, string secret, CancellationToken ct) => vault.StoreAsync(Scope(AppPurpose, appId), secret, ct);
    public Task<string> RevealAppSecretAsync(Guid appId, string reference, CancellationToken ct) => vault.RevealAsync(Scope(AppPurpose, appId), reference, ct);
    public Task ForgetAppSecretAsync(Guid appId, string reference, CancellationToken ct) => vault.DeleteAsync(Scope(AppPurpose, appId), reference, ct);

    public Task<string> StoreOAuthAsync(Guid stateId, string secret, CancellationToken ct) => vault.StoreAsync(Scope(OAuthPurpose, stateId), secret, ct);
    public Task<string> RevealOAuthAsync(Guid stateId, string reference, CancellationToken ct) => vault.RevealAsync(Scope(OAuthPurpose, stateId), reference, ct);
    public Task ForgetOAuthAsync(Guid stateId, string reference, CancellationToken ct) => vault.DeleteAsync(Scope(OAuthPurpose, stateId), reference, ct);
}

/// <summary>Appends to the audit trail (in the caller's save).</summary>
public sealed class AuditTrail(IRepository<Core.Audit.AuditEntry> entries, IAccessScopes access, TimeProvider clock)
{
    public Task RecordAsync(string action, Guid? accountId, Guid? postId, string? detail, CancellationToken ct)
    {
        var entry = Core.Audit.AuditEntry.Record(action, access.UserId ?? "system", access.ActorId, accountId, postId, detail, clock.GetUtcNow());
        return entries.AddAsync(entry, ct);
    }
}

/// <summary>Messages that must never carry a secret: replaces every occurrence of each secret in the text.</summary>
public static class Redact
{
    public const string Mask = "***";

    public static string Secrets(string? text, params string?[] secrets)
    {
        if (string.IsNullOrEmpty(text)) return "";
        foreach (var secret in secrets)
            if (!string.IsNullOrEmpty(secret)) text = text.Replace(secret, Mask, StringComparison.Ordinal);
        return text;
    }
}
