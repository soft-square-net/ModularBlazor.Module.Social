using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Social.Core.Posts;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Ports;

/// <summary>A published story, as readers get it (Content's public read; nothing of a draft).</summary>
/// <param name="Revision">When the live version was published (unix seconds): changes with every new live version, so the idempotency key is per version.</param>
/// <param name="Path">The story's site path in <see cref="Culture"/> (canonical, else the permalink).</param>
public sealed record PublishedStory(string PublicId, string Title, string Revision, string Culture, IReadOnlyList<string> Languages, string Path, string? ImageUrl);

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
}

public sealed record FacebookPage(string Id, string Name, string AccessToken);

/// <summary>The Google sign-in's server side for a YouTube channel (Infrastructure implements it over Google's OAuth endpoints).</summary>
public interface IYouTubeOAuth
{
    string BuildAuthorizeUrl(string state, string codeChallenge);
    /// <summary>Exchanges the code (with the PKCE verifier) for a <em>refresh</em> token, which is what the module keeps (access tokens are short-lived and never stored).</summary>
    Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct);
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
