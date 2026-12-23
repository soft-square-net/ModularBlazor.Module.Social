using Microsoft.Extensions.Options;
using NSubstitute;
using soft.square.net.WebApi.Contracts.Security;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Rules;
using soft.square.net.WebApi.Modules.Social.UseCases.Approval;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Contracts.Workflows;
using soft.square.net.WebApi.Modules.Social.UseCases.Events;
using soft.square.net.WebApi.Modules.Social.UseCases.Rules;
using soft.square.net.WebApi.Modules.Social.UseCases.Scheduling;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Approval;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Data;
using soft.square.net.WebApi.Modules.Social.IntegrationTests.Data;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;
using soft.square.net.WebApi.Modules.Social.UseCases.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases.Settings;
using soft.square.net.WebApi.Modules.Social.UseCases.Videos;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

namespace soft.square.net.WebApi.Modules.Social.IntegrationTests;

public sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; private set; } = now;
    public TestClock() : this(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero)) { }
    public void Advance(TimeSpan by) => Now += by;
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>An in-memory vault: the reference it returns has nothing of the secret in it.</summary>
public sealed class FakeVault : ISecretVault
{
    private readonly Dictionary<string, string> _items = [];
    public int Count => _items.Count;
    public Task<string> StoreAsync(SecretScope scope, string secret, CancellationToken ct)
    {
        var reference = "vault:" + Guid.NewGuid().ToString("N");
        _items[reference] = secret;
        return Task.FromResult(reference);
    }
    public Task<string> RevealAsync(SecretScope scope, string reference, CancellationToken ct) => Task.FromResult(_items[reference]);
    public Task DeleteAsync(SecretScope scope, string reference, CancellationToken ct) { _items.Remove(reference); return Task.CompletedTask; }
    public bool Holds(string reference) => _items.ContainsKey(reference);
}

/// <summary>A provider that counts what it is asked and answers what the test says. It never opens a connection.</summary>
public sealed class FakeNetwork(string key) : ISocialNetwork
{
    public string Key => key;
    public int Connects, Publishes, Deletes;
    public List<PublishRequest> Published { get; } = [];
    public Func<NetworkOutcome<PublishedItem>> OnPublish { get; set; } = () => NetworkOutcome<PublishedItem>.Success(new PublishedItem("ext-1", "https://net.test/ext-1"));
    public Func<ConnectRequest, NetworkOutcome<ConnectedTarget>> OnConnect { get; set; } = r => NetworkOutcome<ConnectedTarget>.Success(new ConnectedTarget(key == "telegram" ? "chan-1" : r.Target, key == "telegram" ? "Newsroom channel" : "Page " + r.Target));
    public int MaxLength { get; set; } = 1000;

    public int Limit(bool withImage) => MaxLength;
    public int Measure(string text, string linkUrl) => text.Length + linkUrl.Length;

    public Task<NetworkOutcome<ConnectedTarget>> ConnectAsync(ConnectRequest request, CancellationToken ct) { Connects++; return Task.FromResult(OnConnect(request)); }
    public Task<NetworkOutcome<PublishedItem>> PublishAsync(PublishRequest request, CancellationToken ct) { Publishes++; Published.Add(request); return Task.FromResult(OnPublish()); }
    public Task<NetworkOutcome<bool>> DeleteAsync(DeleteRequest request, CancellationToken ct) { Deletes++; return Task.FromResult(NetworkOutcome<bool>.Success(true)); }

    // The read-back (S5): off until a test turns it on, like a network that gives nothing (Telegram's Bot API).
    public bool SupportsStats { get; set; }
    public bool SupportsComments { get; set; }
    public int StatsReads, CommentReads;
    public List<string> StatsTokens { get; } = [];
    public Func<StatsRequest, NetworkOutcome<PostStats>> OnStats { get; set; } = _ => NetworkOutcome<PostStats>.Success(new PostStats(100, 10, 2, 3));
    public Func<CommentsRequest, NetworkOutcome<CommentBatch>> OnComments { get; set; } = _ => NetworkOutcome<CommentBatch>.Success(new CommentBatch([], null));
    public Task<NetworkOutcome<PostStats>> ReadStatsAsync(StatsRequest request, CancellationToken ct) { StatsReads++; StatsTokens.Add(request.Credential); return Task.FromResult(OnStats(request)); }
    public Task<NetworkOutcome<CommentBatch>> ReadCommentsAsync(CommentsRequest request, CancellationToken ct) { CommentReads++; return Task.FromResult(OnComments(request)); }
}

public sealed class FakeStories : IPublishedStorySource
{
    public PublishedStory? Story { get; set; } = new("story1", "عنوان الخبر", "1700000000", "ar", ["ar", "en"], "/ar/story1", "https://news.test/i.jpg", "ar");
    public List<string?> Asked { get; } = [];
    public Task<PublishedStory?> GetAsync(string publicId, string? culture, CancellationToken ct) { Asked.Add(culture); return Task.FromResult(Story); }
}

public sealed class FakeTournaments : IPublishedTournamentSource
{
    public PublishedTournament? Tournament { get; set; } = new(1, "دوري الفجر", new Dictionary<int, string> { [1] = "الأهلي", [2] = "الزمالك", [3] = "Pyramids FC" });
    public List<(int Id, string Culture)> Asked { get; } = [];
    public Task<PublishedTournament?> GetAsync(int tournamentId, string culture, CancellationToken ct) { Asked.Add((tournamentId, culture)); return Task.FromResult(Tournament); }
}

public sealed class FakeLegal : ILegalEntityStatusReader
{
    public bool Complete { get; set; } = true;
    public bool HasSigner { get; set; } = true;
    public string? NameAr { get; set; } = "شركة الأخبار المحدودة";
    public string? NameEn { get; set; } = "News Company Ltd";
    public string? Domain { get; set; } = "news.example";
    /// <summary>Plays an Organization that cannot be read (the real reader's marker).</summary>
    public bool Unreadable { get; set; }
    public Task<LegalEntityStatus> GetStatusAsync(CancellationToken ct) => Unreadable
        ? Task.FromResult(new LegalEntityStatus(false, ["Organization"], PlatformAppsMissing: ["Organization"]))
        : Task.FromResult(new LegalEntityStatus(Complete, Complete ? [] : ["legalName", "taxId"], LegalNameAr: NameAr, LegalNameEn: NameEn, PrimaryDomain: Domain,
            Signer: HasSigner ? new SignerInfo("D. Head", "Head of Development", "رئيس التطوير", "Development", "التطوير", "category") : null,
            PlatformAppsMissing: Complete && HasSigner ? [] : [.. (Complete ? [] : new[] { "LegalName", "TaxId" }), .. (HasSigner ? [] : new[] { "Signer" })]));
}

public sealed class FakeFacebookOAuth : IFacebookOAuth
{
    public List<FacebookPage> Pages { get; set; } = [new("page-1", "Page One", "PAGE-TOKEN-1")];
    public string? LastVerifier;
    public int Exchanges;
    public string BuildAuthorizeUrl(string state, string codeChallenge) => $"https://fb.test/dialog?state={state}&code_challenge={codeChallenge}";
    public Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct)
    {
        Exchanges++; LastVerifier = codeVerifier;
        return Task.FromResult(NetworkOutcome<string>.Success("USER-TOKEN"));
    }
    public Task<NetworkOutcome<IReadOnlyList<FacebookPage>>> ListPagesAsync(string userToken, CancellationToken ct) =>
        Task.FromResult(NetworkOutcome<IReadOnlyList<FacebookPage>>.Success(Pages));
    /// <summary>The person's id in the platform's Meta app; null plays a Meta that does not answer.</summary>
    public string? UserId { get; set; } = "100000000000001";
    public Task<NetworkOutcome<string>> GetUserIdAsync(string userToken, CancellationToken ct) =>
        Task.FromResult(UserId is { } id ? NetworkOutcome<string>.Success(id) : NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "Facebook could not be reached."));
}

/// <summary>
/// YouTube's upload as the port promises it, played by hand (no network): a resumable session that remembers its bytes, chunks that
/// report progress, a session that can be lost, and a failure after N bytes. What the real client sends over HTTP is tested
/// separately in the unit tests, against a stub handler.
/// </summary>
public sealed class FakeYouTubeClient : IYouTubeClient
{
    public YouTubeChannel Channel { get; set; } = new("UCchannel0000000000000001", "قناة الأخبار");
    public string VideoId { get; set; } = "dQw4w9WgXcQ";
    /// <summary>What YouTube answers for the privacy (null: what was asked for). Set to Private to play an unaudited API project.</summary>
    public VideoPrivacy? ForcePrivacy { get; set; }
    /// <summary>The chunk size, in bytes, of this fake's upload.</summary>
    public int Chunk { get; set; } = 4;
    /// <summary>Fails (Unavailable) once the confirmed bytes reach this number; reset after it fired.</summary>
    public long? FailAtBytes { get; set; }
    public NetworkError? UploadError { get; set; }
    public int SessionsStarted, SessionsLost, Uploads, Deletes;
    public List<long> OpenedAt { get; } = [];
    public List<VideoPublish> Requests { get; } = [];
    public List<string> Descriptions { get; } = [];
    public List<string> TokensSeen { get; } = [];
    public string? DeletedVideo;
    public int StatsReads, CommentReads;
    public PostStats Stats { get; set; } = new(1200, 80, null, 6);
    public NetworkError? StatsError { get; set; }
    public List<NetworkComment> CommentList { get; } = [];
    public Task<NetworkOutcome<PostStats>> GetStatsAsync(string refreshToken, string videoId, CancellationToken ct)
    {
        StatsReads++; TokensSeen.Add(refreshToken);
        return Task.FromResult(StatsError is { } e ? NetworkOutcome<PostStats>.Fail(e.Kind, e.Message, e.RetryAfter) : NetworkOutcome<PostStats>.Success(Stats));
    }
    public Task<NetworkOutcome<CommentBatch>> ListCommentsAsync(string refreshToken, string videoId, string? cursor, int max, CancellationToken ct)
    {
        CommentReads++;
        var skip = cursor is null ? 0 : int.Parse(cursor);
        var page = CommentList.Skip(skip).Take(max).ToList();
        return Task.FromResult(NetworkOutcome<CommentBatch>.Success(new CommentBatch(page, skip + max < CommentList.Count ? (skip + max).ToString() : null)));
    }
    private readonly Dictionary<string, long> _sessions = [];

    public Task<NetworkOutcome<YouTubeChannel>> GetChannelAsync(string refreshToken, CancellationToken ct)
    {
        TokensSeen.Add(refreshToken);
        return Task.FromResult(NetworkOutcome<YouTubeChannel>.Success(Channel));
    }

    public async Task<NetworkOutcome<YouTubeUploaded>> UploadAsync(YouTubeUpload upload, CancellationToken ct)
    {
        Uploads++;
        TokensSeen.Add(upload.RefreshToken);
        Requests.Add(upload.Video);
        Descriptions.Add(upload.Description);
        if (UploadError is { } error) return NetworkOutcome<YouTubeUploaded>.Fail(error.Kind, error.Message, error.RetryAfter);

        OpenedAt.Add(0);
        var first = await upload.OpenAt(0, ct);
        if (!first.Ok) return NetworkOutcome<YouTubeUploaded>.Fail(first.Error!.Kind, first.Error.Message);
        var total = first.Value!.Length;
        await first.Value.DisposeAsync();

        var video = upload.Video;
        var session = video.ResumeSessionUri;
        long offset = 0;
        if (session is not null)
        {
            if (_sessions.TryGetValue(session, out var stored)) offset = stored;
            else { SessionsLost++; if (video.SessionLost is { } lost) await lost(ct); session = null; }
        }
        if (session is null)
        {
            session = $"https://upload.test/session/{++SessionsStarted}";
            _sessions[session] = 0;
            if (video.SessionStarted is { } began) await began(session, total, ct);
        }

        while (offset < total)
        {
            OpenedAt.Add(offset);
            var file = await upload.OpenAt(offset, ct);
            if (!file.Ok) return NetworkOutcome<YouTubeUploaded>.Fail(file.Error!.Kind, file.Error.Message);
            await file.Value!.DisposeAsync();
            offset = Math.Min(total, offset + Chunk);
            _sessions[session] = offset;
            if (video.Progress is { } progress) await progress(offset, ct);
            if (FailAtBytes is { } at && offset >= at && offset < total)
            {
                FailAtBytes = null;
                return NetworkOutcome<YouTubeUploaded>.Fail(NetworkErrorKind.Unavailable, "YouTube could not be reached. Try again later.");
            }
        }
        _sessions.Remove(session);
        return NetworkOutcome<YouTubeUploaded>.Success(new YouTubeUploaded(VideoId, ForcePrivacy ?? video.Privacy));
    }

    public Task<NetworkOutcome<bool>> DeleteAsync(string refreshToken, string videoId, CancellationToken ct)
    {
        Deletes++; DeletedVideo = videoId; TokensSeen.Add(refreshToken);
        return Task.FromResult(NetworkOutcome<bool>.Success(true));
    }

    /// <summary>Makes YouTube forget a session (they expire): the next upload with it starts again.</summary>
    public void ExpireSessions() => _sessions.Clear();
}

public sealed class FakeVideoSource : IVideoSource
{
    public int Size { get; set; } = 10;
    public List<(string Ref, long Offset)> Opened { get; } = [];
    public Task<NetworkOutcome<VideoFile>> OpenAsync(string sourceRef, long offset, CancellationToken ct)
    {
        Opened.Add((sourceRef, offset));
        var bytes = new byte[Math.Max(0, Size - (int)offset)];
        return Task.FromResult(NetworkOutcome<VideoFile>.Success(new VideoFile(new MemoryStream(bytes), Size, "video/mp4")));
    }
}

public sealed class FakeYouTubeOAuth : IYouTubeOAuth
{
    public string? LastVerifier;
    public int Exchanges;
    public string BuildAuthorizeUrl(string state, string codeChallenge, string? clientId = null) => $"https://google.test/auth?state={state}&code_challenge={codeChallenge}";
    public Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct)
    {
        Exchanges++; LastVerifier = codeVerifier;
        return Task.FromResult(NetworkOutcome<string>.Success("YT-REFRESH-TOKEN"));
    }
}

/// <summary>The outbox, as far as a test sees it: what the module announced.</summary>
/// <summary>X's API as the port promises it, played by hand: it rotates the refresh token on every call like X does (and keeps a list of the tokens it accepts).</summary>
public sealed class FakeXClient(CredentialRotation rotation) : IXClient
{
    public string Current { get; set; } = "X-REFRESH-1";
    public int Rotations;
    public XUser Me { get; set; } = new("1001", "newsroom", "غرفة الأخبار");
    public NetworkError? PostError { get; set; }
    public List<string> Posted { get; } = [];
    public List<string> TokensSeen { get; } = [];
    public int Posts, Deletes, StatsReads, ImagesOpened;
    public PostStats Stats { get; set; } = new(500, 20, 7, 4);

    /// <summary>X's refresh token is single use: a token that is not the current one is refused, the current one is replaced.</summary>
    private NetworkOutcome<T>? Spend<T>(string token)
    {
        TokensSeen.Add(token);
        if (token != Current) return NetworkOutcome<T>.Fail(NetworkErrorKind.Token, "X refused the account's access.");
        Current = "X-REFRESH-" + (++Rotations + 1);
        rotation.Set(Current);
        return null;
    }

    public Task<NetworkOutcome<XUser>> GetMeAsync(string refreshToken, CancellationToken ct) =>
        Task.FromResult(Spend<XUser>(refreshToken) ?? NetworkOutcome<XUser>.Success(Me));

    public async Task<NetworkOutcome<string>> PostAsync(XPost post, CancellationToken ct)
    {
        Posts++;
        if (Spend<string>(post.RefreshToken) is { } refused) return refused;
        if (PostError is { } e) return NetworkOutcome<string>.Fail(e.Kind, e.Message, e.RetryAfter);
        if (post.Image is not null)
        {
            var opened = await post.Image(ct);
            if (!opened.Ok) return NetworkOutcome<string>.Fail(opened.Error!.Kind, opened.Error.Message);
            ImagesOpened++;
            await opened.Value!.DisposeAsync();
        }
        Posted.Add(post.Text);
        return NetworkOutcome<string>.Success("19000000000000" + Posts);
    }

    public Task<NetworkOutcome<bool>> DeleteAsync(string refreshToken, string postId, CancellationToken ct) { Deletes++; return Task.FromResult(Spend<bool>(refreshToken) ?? NetworkOutcome<bool>.Success(true)); }

    public Task<NetworkOutcome<PostStats>> GetStatsAsync(string refreshToken, string postId, CancellationToken ct) { StatsReads++; return Task.FromResult(Spend<PostStats>(refreshToken) ?? NetworkOutcome<PostStats>.Success(Stats)); }
}

public sealed class FakeXOAuth : IXOAuth
{
    public string BuildAuthorizeUrl(string state, string codeChallenge, string? clientId = null) => $"https://x.test/authorize?state={state}&code_challenge={codeChallenge}";
    public NetworkOutcome<string> Exchanged { get; set; } = NetworkOutcome<string>.Success("X-REFRESH-1");
    public Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct) => Task.FromResult(Exchanged);
}

/// <summary>Instagram's publishing as the port promises it: records the caption and image, and can fail.</summary>
public sealed class FakeInstagramClient : IInstagramClient
{
    public List<(string Image, string Caption)> Published { get; } = [];
    public NetworkError? PublishError { get; set; }
    public int StatsReads, CommentReads;
    public List<string> TokensSeen { get; } = [];
    public PostStats Stats { get; set; } = new(null, 12, null, 3);
    public Task<NetworkOutcome<ConnectedTarget>> GetAccountAsync(string token, string igUserId, CancellationToken ct) =>
        Task.FromResult(NetworkOutcome<ConnectedTarget>.Success(new ConnectedTarget(igUserId, "@newsroom_ig")));
    public Task<NetworkOutcome<PublishedItem>> PublishImageAsync(string token, string igUserId, string imageUrl, string caption, CancellationToken ct)
    {
        TokensSeen.Add(token);
        if (PublishError is { } e) return Task.FromResult(NetworkOutcome<PublishedItem>.Fail(e.Kind, e.Message, e.RetryAfter));
        Published.Add((imageUrl, caption));
        return Task.FromResult(NetworkOutcome<PublishedItem>.Success(new PublishedItem("1789" + Published.Count, "https://www.instagram.com/p/ABC/")));
    }
    public Task<NetworkOutcome<PostStats>> GetStatsAsync(string token, string mediaId, CancellationToken ct) { StatsReads++; return Task.FromResult(NetworkOutcome<PostStats>.Success(Stats)); }
    public Task<NetworkOutcome<CommentBatch>> ListCommentsAsync(string token, string mediaId, string? cursor, int max, CancellationToken ct) { CommentReads++; return Task.FromResult(NetworkOutcome<CommentBatch>.Success(new CommentBatch([], null))); }
}

public sealed class FakeInstagramOAuth : IInstagramOAuth
{
    public List<InstagramAccountInfo> Accounts { get; } = [new("1784", "newsroom_ig", "555", "صفحة الأخبار", "PAGE-TOKEN-1")];
    public string BuildAuthorizeUrl(string state, string codeChallenge) => $"https://meta.test/dialog?state={state}&code_challenge={codeChallenge}";
    public Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct) => Task.FromResult(NetworkOutcome<string>.Success("USER-TOKEN-1"));
    public Task<NetworkOutcome<IReadOnlyList<InstagramAccountInfo>>> ListAccountsAsync(string userToken, CancellationToken ct) =>
        Task.FromResult(NetworkOutcome<IReadOnlyList<InstagramAccountInfo>>.Success(Accounts));
    public string? UserId { get; set; } = "100000000000001";
    public Task<NetworkOutcome<string>> GetUserIdAsync(string userToken, CancellationToken ct) =>
        Task.FromResult(UserId is { } id ? NetworkOutcome<string>.Success(id) : NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "Meta could not be reached."));
}

/// <summary>LinkedIn's sign-in and posting as the ports promise them: records which app each call used, and can fail.</summary>
public sealed class FakeLinkedInOAuth(IAppCredentials apps) : ILinkedInOAuth
{
    public string? ClientIdUsed;
    public NetworkOutcome<string> Exchanged { get; set; } = NetworkOutcome<string>.Success("LI-REFRESH-1");
    public async Task<string?> BuildAuthorizeUrlAsync(string state, CancellationToken ct)
    {
        var app = await apps.ResolveAsync(SocialNetworkKeys.LinkedIn, ct);
        ClientIdUsed = app?.ClientId;
        return app is null ? null : $"https://linkedin.test/authorize?client_id={app.ClientId}&state={state}";
    }
    public async Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, CancellationToken ct) { ClientIdUsed = (await apps.ResolveAsync(SocialNetworkKeys.LinkedIn, ct))?.ClientId; return Exchanged; }
}

public sealed class FakeLinkedInClient(IAppCredentials apps) : ILinkedInClient
{
    public List<LinkedInOrganization> Organizations { get; } = [new("5001", "شركة الأخبار")];
    public NetworkError? PostError { get; set; }
    public List<(string Org, string Text, string Link, string Title)> Posted { get; } = [];
    public List<string> TokensSeen { get; } = [];
    public List<string?> AppsSeen { get; } = [];
    public List<string> Deleted { get; } = [];
    private async Task Seen(string token, CancellationToken ct) { TokensSeen.Add(token); AppsSeen.Add((await apps.ResolveAsync(SocialNetworkKeys.LinkedIn, ct))?.ClientId); }
    public async Task<NetworkOutcome<IReadOnlyList<LinkedInOrganization>>> ListOrganizationsAsync(string refreshToken, CancellationToken ct)
    {
        await Seen(refreshToken, ct);
        return NetworkOutcome<IReadOnlyList<LinkedInOrganization>>.Success(Organizations);
    }
    public async Task<NetworkOutcome<string>> PostAsync(string refreshToken, string organizationId, string text, string linkUrl, string title, CancellationToken ct)
    {
        await Seen(refreshToken, ct);
        if (PostError is { } e) return NetworkOutcome<string>.Fail(e.Kind, e.Message, e.RetryAfter);
        Posted.Add((organizationId, text, linkUrl, title));
        return NetworkOutcome<string>.Success("urn:li:share:70000" + Posted.Count);
    }
    public async Task<NetworkOutcome<bool>> DeleteAsync(string refreshToken, string postUrn, CancellationToken ct) { await Seen(refreshToken, ct); Deleted.Add(postUrn); return NetworkOutcome<bool>.Success(true); }
}

public sealed class FakeTikTokOAuth(IAppCredentials apps) : ITikTokOAuth
{
    public string? ClientIdUsed;
    public async Task<string?> BuildAuthorizeUrlAsync(string state, string codeChallenge, CancellationToken ct)
    {
        var app = await apps.ResolveAsync(SocialNetworkKeys.TikTok, ct);
        ClientIdUsed = app?.ClientId;
        return app is null ? null : $"https://tiktok.test/authorize?client_key={app.ClientId}&state={state}&code_challenge={codeChallenge}";
    }
    public Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct) => Task.FromResult(NetworkOutcome<string>.Success("TT-REFRESH-1"));
}

/// <summary>TikTok's posting: its refresh token may be replaced on use (like X's), an unaudited client is forced private.</summary>
public sealed class FakeTikTokClient(CredentialRotation rotation, IAppCredentials apps, SocialOptions settings) : ITikTokClient
{
    public string Current { get; set; } = "TT-REFRESH-1";
    public int Rotations;
    public NetworkError? PostError { get; set; }
    public List<(string Caption, bool Private, long Size)> Posted { get; } = [];
    public List<string> TokensSeen { get; } = [];
    public List<string?> AppsSeen { get; } = [];
    public List<long> Progress { get; } = [];

    private async Task<NetworkOutcome<T>?> Spend<T>(string token, CancellationToken ct)
    {
        TokensSeen.Add(token);
        AppsSeen.Add((await apps.ResolveAsync(SocialNetworkKeys.TikTok, ct))?.ClientId);
        if (token != Current) return NetworkOutcome<T>.Fail(NetworkErrorKind.Token, "TikTok refused the account's access.");
        Current = "TT-REFRESH-" + (++Rotations + 1);
        rotation.Set(Current);
        return null;
    }

    public async Task<NetworkOutcome<TikTokUser>> GetUserAsync(string refreshToken, CancellationToken ct) =>
        await Spend<TikTokUser>(refreshToken, ct) ?? NetworkOutcome<TikTokUser>.Success(new TikTokUser("open-1", "newsroom_tt"));

    public async Task<NetworkOutcome<TikTokPosted>> PostVideoAsync(TikTokPost post, CancellationToken ct)
    {
        if (await Spend<TikTokPosted>(post.RefreshToken, ct) is { } refused) return refused;
        if (PostError is { } e) return NetworkOutcome<TikTokPosted>.Fail(e.Kind, e.Message, e.RetryAfter);
        var file = await post.OpenAt(0, ct);
        if (!file.Ok) return NetworkOutcome<TikTokPosted>.Fail(file.Error!.Kind, file.Error.Message);
        var size = file.Value!.Length;
        await file.Value.DisposeAsync();
        if (post.Progress is { } progress) { await progress(size, ct); Progress.Add(size); }
        Posted.Add((post.Caption, post.Private, size));
        return NetworkOutcome<TikTokPosted>.Success(new TikTokPosted("pub-" + Posted.Count, "76000" + Posted.Count, null, !post.Private && !settings.TikTok.Audited));
    }
}

public sealed class FakeEvents : IIntegrationEvents
{
    public List<IntegrationEnvelope> Published { get; } = [];
    public IntegrationEnvelope Publish(string type, object data, string subject, string? unitPath = null, string? orgId = null)
    {
        var envelope = new IntegrationEnvelope(Guid.NewGuid(), type, "acme", subject, DateTimeOffset.UtcNow, "c", "social",
            System.Text.Json.JsonSerializer.SerializeToElement(data, IntegrationEnvelope.JsonOptions), orgId, unitPath);
        Published.Add(envelope);
        return envelope;
    }
}

/// <summary>A token revoke that records what it was asked and answers as told (never a network).</summary>
public sealed class FakeRevoker : ITokenRevoker
{
    public HashSet<string> Networks { get; } = [SocialNetworkKeys.X, SocialNetworkKeys.LinkedIn, SocialNetworkKeys.TikTok, SocialNetworkKeys.YouTube];
    public List<(string Network, string Token, bool OwnApp)> Calls { get; } = [];
    /// <summary>What the next calls answer (null: success). Set to a failure to see the retry path.</summary>
    public NetworkError? Answer { get; set; }
    public Exception? Throw { get; set; }
    public bool Supports(string network) => Networks.Contains(network);
    public Task<NetworkOutcome<bool>> RevokeAsync(string network, string token, bool ownApp, CancellationToken ct)
    {
        Calls.Add((network, token, ownApp));
        if (Throw is not null) throw Throw;
        return Task.FromResult(Answer is null ? NetworkOutcome<bool>.Success(true) : NetworkOutcome<bool>.Fail(Answer.Kind, Answer.Message));
    }
}

/// <summary>The module wired by hand over a real (SQLite) database, the platform's repositories and fakes for everything outside.</summary>
public sealed class Harness : IDisposable
{
    public const string Tenant = "acme";
    private readonly SocialDatabase _db = new();

    public SocialDbContext Context { get; }
    public TestClock Clock { get; } = new();
    public FakeVault Vault { get; } = new();
    public FakeNetwork Telegram { get; } = new(SocialNetworkKeys.Telegram);
    public FakeNetwork Facebook { get; } = new(SocialNetworkKeys.Facebook);
    public FakeStories Stories { get; } = new();
    public FakeTournaments Tournaments { get; } = new();
    public FakeLegal Legal { get; } = new();
    public FakeFacebookOAuth OAuth { get; } = new();
    public FakeYouTubeClient YouTube { get; } = new();
    public FakeVideoSource VideoFiles { get; } = new();
    public CredentialRotation Rotation { get; } = new();
    public FakeXClient XApi { get; }
    public FakeXOAuth XOAuth { get; } = new();
    public FakeInstagramClient InstagramApi { get; } = new();
    public FakeInstagramOAuth InstagramOAuth { get; } = new();
    public AppSelection Selection { get; } = new();
    public FakeLinkedInClient LinkedInApi { get; }
    public FakeLinkedInOAuth LinkedInOAuth { get; }
    public FakeTikTokClient TikTokApi { get; }
    public FakeTikTokOAuth TikTokOAuth { get; }
    public EfRepository<SocialDbContext, TenantApp> TenantApps { get; }
    public AppCredentials AppCreds { get; }
    public FakeYouTubeOAuth YouTubeOAuth { get; } = new();
    public IAccessScopes Access { get; } = Substitute.For<IAccessScopes>();
    public FakeEvents Events { get; } = new();
    public const string Engine = "engine";
    /// <summary>Who holds the approval permission on a record (the platform's own check, as the module sees its answer).</summary>
    public HashSet<string> Approvers { get; } = ["approver-1", "approver-2"];
    public SocialOptions Settings { get; } = new() { SiteBaseUrl = "https://news.test", Facebook = { AppId = "1234", AppSecret = "fake-app-secret", RedirectUri = "https://app.test/social/oauth/facebook" },
        YouTube = { ClientId = "client-1", ClientSecret = "fake-client-secret", RedirectUri = "https://app.test/social/oauth/youtube" },
        X = { ClientId = "x-client", ClientSecret = "fake-x-secret", RedirectUri = "https://app.test/social/oauth/x" },
        Instagram = { RedirectUri = "https://app.test/social/oauth/instagram" },
        LinkedIn = { ClientId = "li-client", ClientSecret = "fake-li-secret", RedirectUri = "https://app.test/social/oauth/linkedin" },
        TikTok = { ClientId = "tt-client", ClientSecret = "fake-tt-secret", RedirectUri = "https://app.test/social/oauth/tiktok", StatusPollSeconds = 0 } };

    public EfRepository<SocialDbContext, SocialAccount> Accounts { get; }
    public EfRepository<SocialDbContext, SocialPost> Posts { get; }
    public EfRepository<SocialDbContext, AuditEntry> Audit { get; }
    public EfRepository<SocialDbContext, SocialRule> Rules { get; }
    public EfRepository<SocialDbContext, OAuthState> States { get; }
    public EfRepository<SocialDbContext, PostVideo> Videos { get; }
    public EfRepository<SocialDbContext, soft.square.net.WebApi.Modules.Social.Core.Stats.SocialMetric> Metrics { get; }
    public EfRepository<SocialDbContext, soft.square.net.WebApi.Modules.Social.Core.Stats.SocialComment> Comments { get; }
    public EfRepository<SocialDbContext, soft.square.net.WebApi.Modules.Social.Core.Stats.ApiUsage> Usage { get; }
    public EfRepository<SocialDbContext, soft.square.net.WebApi.Modules.Social.Core.PlatformSettings> SettingsRepo { get; }
    public PlatformApps Apps { get; }
    public SocialSecrets Secrets { get; }
    public SocialNetworks Networks { get; }
    public AuditTrail AuditTrail { get; }
    public AccountConnector Connector { get; }
    // The public legal pages and Meta's data-deletion callback.
    public EfRepository<SocialDbContext, soft.square.net.WebApi.Modules.Social.Core.Legal.LegalSnapshot> LegalRepo => new(Context);
    public EfRepository<SocialDbContext, DataDeletionRequest> DeletionRepo => new(Context);
    public soft.square.net.WebApi.Modules.Social.UseCases.Legal.LegalSnapshots LegalCopy => new(LegalRepo, Clock, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
    public soft.square.net.WebApi.Modules.Social.UseCases.Legal.LegalPagesService Pages => new(LegalRepo, Apps, Options);
    public soft.square.net.WebApi.Modules.Social.UseCases.Legal.DataDeletionService Deletions => new(DeletionRepo, Options, Pages, AuditTrail, Clock, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
    public FakeRevoker Revoker { get; } = new();
    public EfRepository<SocialDbContext, PendingRevocation> PendingRepo => new(Context);
    public soft.square.net.WebApi.Modules.Social.UseCases.Accounts.TokenDisposal Tokens => new(Revoker, Secrets, PendingRepo, AuditTrail, Clock, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
    public soft.square.net.WebApi.Modules.Social.UseCases.Legal.TenantErasure Erasure => new(Accounts, Posts, Comments, Metrics, Tokens, AuditTrail, Clock);
    public soft.square.net.WebApi.Modules.Social.UseCases.Legal.TenantDeauthorization Deauthorizer => new(Accounts, Tokens, AuditTrail, Clock);
    public soft.square.net.WebApi.Modules.Social.UseCases.Legal.DeauthorizationService DeauthorizationOver(soft.square.net.WebApi.Modules.Social.UseCases.Legal.IMetaDeauthorization across) =>
        new(across, Options, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
    /// <summary>What a signed-in visit to the Accounts or Settings page does: copy Organization's public details for the anonymous pages.</summary>
    public async Task RefreshLegalCopyAsync() => await LegalCopy.RefreshAsync(await Legal.GetStatusAsync(default), default);
    private IOptions<SocialOptions> Options => Microsoft.Extensions.Options.Options.Create(Settings);

    public Harness(string user = "user-1")
    {
        Access.UserId.Returns(user);
        Access.ActorId.Returns((string?)null);
        Access.HasPermissionAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);
        Access.HasPermissionAsync(Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(true);
        Access.UserHasPermissionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(call => Approvers.Contains((string)call[0]));
        Identities.ClientIdOf("social").Returns(Engine);
        Context = _db.For(Tenant);
        Accounts = new(Context); Posts = new(Context); Audit = new(Context); Rules = new(Context); States = new(Context); Videos = new(Context); Metrics = new(Context); Comments = new(Context); Usage = new(Context); SettingsRepo = new(Context); TenantApps = new(Context); Apps = new(SettingsRepo);
        var tenant = Substitute.For<ITenantContext>();
        tenant.Tenant.Returns(new TenantInfo(Tenant, Tenant, TenantStatus.Active, [], "", ""));
        Secrets = new SocialSecrets(Vault, tenant);
        AppCreds = new AppCredentials(Selection, TenantApps, Secrets, Options);
        XApi = new FakeXClient(Rotation);
        LinkedInApi = new FakeLinkedInClient(AppCreds); LinkedInOAuth = new FakeLinkedInOAuth(AppCreds);
        TikTokApi = new FakeTikTokClient(Rotation, AppCreds, Settings); TikTokOAuth = new FakeTikTokOAuth(AppCreds);
        Networks = new SocialNetworks([Telegram, Facebook, new YouTubeNetwork(YouTube, VideoFiles), new XNetwork(XApi, VideoFiles, Options), new InstagramNetwork(InstagramApi, Options), new LinkedInNetwork(LinkedInApi), new TikTokNetwork(TikTokApi, VideoFiles, Options)]);
        AuditTrail = new AuditTrail(Audit, Access, Clock);
        Connector = new AccountConnector(Networks, Secrets, Accounts, AuditTrail, Access, Clock, Legal, Rotation, Selection);
    }

    /// <summary>Another replica: its own context over the same database.</summary>
    public SocialDbContext Replica() => _db.For(Tenant);

    public void SignInAs(string user) => Access.UserId.Returns(user);

    public IWorkflowIdentities Identities { get; } = Substitute.For<IWorkflowIdentities>();
    public soft.square.net.WebApi.Contracts.ModuleManifest Manifest { get; } = new soft.square.net.WebApi.Modules.Social.Web.SocialModule().Manifest;
    public ApprovalSubmitter Submitter => new(Events);
    public AppliedCommandStore Applied => new(Context);
    public PostWorkflowRecords Records => new(Posts, Applied);
    public ApprovalWorkflow Workflow => new(Records, Posts, Applied, AuditTrail, Options, Clock);
    public WorkflowCommandGuard CommandGuard => new(Identities, Access);
    public WorkflowEventGuard EventGuard => new(Identities, Access);
    public WorkflowApproversGuard ApproversGuard => new(Identities, Access);
    public SubmitPostHandler SubmitPost() => new(Guard, Submitter, Posts, AuditTrail);
    /// <summary>The next calls are the workflow engine's: its service identity, not acting as anyone.</summary>
    public void AsEngine() => Access.UserId.Returns(Engine);
    public PostSender Sender => new(Secrets, Accounts, Posts, AuditTrail, Options, Clock, Videos, Events, Credentials, Budget);
    public PostNowHandler PostNow() => new(Stories, Networks, Sender, Accounts, Posts, Access, Options, Clock);
    public DraftGuard Guard => new(Posts, Accounts, Networks, Access);
    public StoryEventsService StoryEvents => new(Rules, Accounts, Posts, Networks, Stories, Submitter, AuditTrail, Options, Clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<StoryEventsService>.Instance, Purger);
    public TournamentEventsService TournamentEvents => new(Rules, Accounts, Posts, Networks, Tournaments, Submitter, AuditTrail, Options, Clock);
    public ScheduledPostRunner Runner => new(Posts, Accounts, Networks, Sender, Options, Clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<ScheduledPostRunner>.Instance);
    public SendPostHandler SendPost() => new(Guard, Sender, Access);
    public SchedulePostHandler SchedulePost() => new(Guard, Posts, AuditTrail, Access, Clock);
    public CancelPostHandler CancelPost() => new(Guard, Posts, AuditTrail);
    public CreateRuleHandler CreateRule() => new(Rules, Accounts, AuditTrail, Access, Clock);
    public UpdateRuleHandler UpdateRule() => new(Rules, Accounts, AuditTrail, Clock);
    public DeleteRuleHandler DeleteRule() => new(Rules, AuditTrail);
    public DeletePostHandler DeletePost() => new(Posts, Accounts, Networks, Secrets, AuditTrail, Access, Clock, Purger, Credentials);
    public StartFacebookHandler StartFacebook() => new(OAuth, Secrets, States, Connector, Apps, Options, Access, Clock);
    public UpdateSettingsHandler UpdateSettings() => new(SettingsRepo, Apps, Legal, AuditTrail, Access, Clock, LegalCopy, Options);
    public GetSettingsHandler GetSettings() => new(Apps, Legal, LegalCopy, Options);
    public Task SetMailboxAsync(string mailbox = "press@example.com") => UpdateSettings().Handle(new UpdateSettingsCommand(mailbox), default).AsTask();
    public FacebookPages FacebookPages => new(OAuth, Connector, Secrets, States, Clock);
    public CompleteFacebookHandler CompleteFacebook() => new(OAuth, Secrets, States, FacebookPages, Access, Clock);
    public SelectFacebookPageHandler SelectFacebookPage() => new(Secrets, States, FacebookPages, Access, Clock);
    public CreateVideoDraftHandler CreateVideo() => new(Stories, Accounts, Posts, Videos, AuditTrail, Access, Options, Clock);
    public UpdateVideoHandler UpdateVideo() => new(Guard, Videos, Posts, AuditTrail, Options);
    public GetVideoHandler GetVideo() => new(Posts, Videos, Accounts, Options);
    public ListVideosHandler ListVideos() => new(Posts, Videos, Accounts, Options);
    public ListEmbedsHandler ListEmbeds() => new(Posts, Videos, Options);
    public StartYouTubeHandler StartYouTube() => new(YouTubeOAuth, Secrets, States, AppStarter, Options, Access, Clock);
    public CompleteYouTubeHandler CompleteYouTube() => new(YouTubeOAuth, Secrets, States, Connector, Selection, Access, Clock);
    public AccountCredentials Credentials => new(Rotation, Secrets, Accounts, AuditTrail, Leases, Options, Selection);
    public GetReadinessHandler Readiness() => new(Legal, Options, Networks, Apps, Budget, LegalCopy);
    public StartXHandler StartX() => new(XOAuth, Secrets, States, AppStarter, Options, Access, Clock);
    public CompleteXHandler CompleteX() => new(XOAuth, Secrets, States, Connector, Selection, Access, Clock);
    public AppStart AppStarter => new(Connector, Apps, TenantApps, Options, Selection);
    public LinkedInOrganizations LiOrganizations => new(LinkedInApi, Connector, Secrets, States, Clock);
    public StartLinkedInHandler StartLinkedIn() => new(LinkedInOAuth, Secrets, States, AppStarter, Options, Access, Clock);
    public CompleteLinkedInHandler CompleteLinkedIn() => new(LinkedInOAuth, Secrets, States, LiOrganizations, Selection, Access, Clock);
    public SelectLinkedInOrganizationHandler SelectLinkedIn() => new(Secrets, States, LiOrganizations, Selection, Access, Clock);
    public StartTikTokHandler StartTikTok() => new(TikTokOAuth, Secrets, States, AppStarter, Options, Access, Clock);
    public CompleteTikTokHandler CompleteTikTok() => new(TikTokOAuth, Secrets, States, Connector, Selection, Access, Clock);
    public SetOwnAppHandler SetOwnApp() => new(TenantApps, Accounts, Secrets, AuditTrail, Access, Options, Clock);
    public RemoveOwnAppHandler RemoveOwnApp() => new(TenantApps, Accounts, Secrets, AuditTrail, Access);
    public ListOwnAppsHandler ListOwnApps() => new(TenantApps, Options);
    public async Task<SocialAccount> ConnectedLinkedInAsync(string refresh = "LI-REFRESH-1", string org = "5001", bool ownApp = false)
    {
        var result = await Connector.ConnectAsync(SocialNetworkKeys.LinkedIn, refresh, org, default, ownApp);
        Assert.True(result.IsSuccess, string.Join(";", result.Errors));
        return (await Accounts.GetByIdAsync(result.Value.Id))!;
    }
    public async Task<SocialAccount> ConnectedTikTokAsync(bool ownApp = false)
    {
        var result = await Connector.ConnectAsync(SocialNetworkKeys.TikTok, TikTokApi.Current, "", default, ownApp);
        Assert.True(result.IsSuccess, string.Join(";", result.Errors));
        return (await Accounts.GetByIdAsync(result.Value.Id))!;
    }
    public InstagramAccounts IgAccounts => new(InstagramOAuth, Connector, Secrets, States, Clock);
    public StartInstagramHandler StartInstagram() => new(InstagramOAuth, Secrets, States, Connector, Apps, Options, Access, Clock);
    public CompleteInstagramHandler CompleteInstagram() => new(InstagramOAuth, Secrets, States, IgAccounts, Access, Clock);
    public SelectInstagramAccountHandler SelectInstagram() => new(Secrets, States, IgAccounts, Access, Clock);

    /// <summary>A connected X account through the real connector (the refresh token "X-REFRESH-1" is the one X would have issued; connecting rotates it once).</summary>
    public async Task<SocialAccount> ConnectedXAsync()
    {
        var result = await Connector.ConnectAsync(SocialNetworkKeys.X, XApi.Current, "", default);
        Assert.True(result.IsSuccess, string.Join(";", result.Errors));
        return (await Accounts.GetByIdAsync(result.Value.Id))!;
    }

    public async Task<SocialAccount> ConnectedInstagramAsync()
    {
        var result = await Connector.ConnectAsync(SocialNetworkKeys.Instagram, "PAGE-TOKEN-1", "1784", default);
        Assert.True(result.IsSuccess, string.Join(";", result.Errors));
        return (await Accounts.GetByIdAsync(result.Value.Id))!;
    }

    public soft.square.net.WebApi.Modules.Social.UseCases.Stats.CommentPurger Purger => new(Comments, Metrics, AuditTrail);
    public soft.square.net.WebApi.Modules.Social.UseCases.Stats.UsageBudget Budget => new(Usage, Counter, Options, Clock);
    public soft.square.net.WebApi.Modules.Social.Infrastructure.Data.AccountLeases Leases => new(Context, Clock);
    public soft.square.net.WebApi.Modules.Social.Infrastructure.Data.UsageCounter Counter => new(Context);
    public soft.square.net.WebApi.Modules.Social.UseCases.Stats.MetricsRunner Metric => new(Metrics, Posts, Accounts, Comments, Networks, Secrets, Budget, AuditTrail, Credentials, Events, Options, Clock,
        Microsoft.Extensions.Logging.Abstractions.NullLogger<soft.square.net.WebApi.Modules.Social.UseCases.Stats.MetricsRunner>.Instance);
    public soft.square.net.WebApi.Modules.Social.UseCases.Stats.GetStoryStatsHandler StoryStats() => new(Posts, Metrics, Comments, Accounts, Networks);
    public soft.square.net.WebApi.Modules.Social.UseCases.Stats.GetPostStatsHandler PostStats() => new(Posts, Metrics, Comments, Accounts, Networks);
    public soft.square.net.WebApi.Modules.Social.UseCases.Stats.RefreshStatsHandler RefreshStats() => new(Posts, Metrics, Comments, Accounts, Networks, Access, Clock);
    public soft.square.net.WebApi.Modules.Social.UseCases.Stats.ListCommentsHandler ListComments() => new(Posts, Comments, Options);
    public soft.square.net.WebApi.Modules.Social.UseCases.Stats.PurgeCommentsHandler PurgeComments() => new(Posts, Purger, Access);
    public DisconnectAccountHandler Disconnect() => new(Accounts, Tokens, AuditTrail, Clock);

    /// <summary>A connected YouTube channel, made through the real connector (the refresh token goes to the vault).</summary>
    public async Task<SocialAccount> ConnectedYouTubeAsync(string refresh = "YT-REFRESH-TOKEN")
    {
        var result = await Connector.ConnectAsync(SocialNetworkKeys.YouTube, refresh, "", default);
        Assert.True(result.IsSuccess, string.Join(";", result.Errors));
        return (await Accounts.GetByIdAsync(result.Value.Id))!;
    }

    /// <summary>A connected Telegram account, made through the real connector (the token "TG-TOKEN" goes to the vault).</summary>
    public async Task<SocialAccount> ConnectedTelegramAsync(string token = "TG-TOKEN")
    {
        var result = await Connector.ConnectAsync(SocialNetworkKeys.Telegram, token, "@newsroom", default);
        Assert.True(result.IsSuccess);
        return (await Accounts.GetByIdAsync(result.Value.Id))!;
    }

    public void Dispose() { Context.Dispose(); _db.Dispose(); }
}
