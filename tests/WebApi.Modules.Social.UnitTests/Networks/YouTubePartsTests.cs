using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;
using soft.square.net.WebApi.Modules.Social.UnitTests.Support;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;
using soft.square.net.WebApi.Modules.Social.UseCases.Videos;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Networks;

public class PostVideoTests
{
    private static PostVideo Make(string title = "عنوان", string source = "https://news.test/v.mp4", IEnumerable<string>? tags = null, string? category = null, string? language = "ar") =>
        PostVideo.Create(Guid.NewGuid(), source, title, tags, VideoPrivacy.Private, false, category, language);

    [Fact]
    public void A_video_keeps_what_it_is_given_trimmed_and_with_defaults()
    {
        var video = Make(" عنوان ", tags: [" أخبار ", "تقرير", "أخبار", ""]);

        Assert.Equal("عنوان", video.Title);
        Assert.Equal(["أخبار", "تقرير"], video.Tags);
        Assert.Equal("25", video.CategoryId);
        Assert.Equal(VideoPrivacy.Private, video.Privacy);
        Assert.Null(video.VideoId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a <b>")]
    public void A_bad_title_is_refused(string title) => Assert.Throws<DomainException>(() => Make(title));

    [Fact]
    public void A_title_over_100_characters_is_refused() => Assert.Throws<DomainException>(() => Make(new string('x', 101)));

    [Theory]
    [InlineData("ftp://x/v.mp4")]
    [InlineData("/relative/v.mp4")]
    [InlineData("not a url")]
    public void The_file_must_be_a_full_http_address(string source) => Assert.Throws<DomainException>(() => Make(source: source));

    [Theory]
    [InlineData("a,b")]
    [InlineData("a<b")]
    public void A_tag_with_a_comma_or_markup_is_refused(string tag) => Assert.Throws<DomainException>(() => Make(tags: [tag]));

    [Fact]
    public void Tags_are_limited_together_and_each()
    {
        Assert.Throws<DomainException>(() => Make(tags: [new string('x', 101)]));
        Assert.Throws<DomainException>(() => Make(tags: Enumerable.Range(0, 20).Select(i => new string((char)('a' + i), 30))));
    }

    [Theory]
    [InlineData("x1")]
    [InlineData("1234567890123")]
    public void The_category_is_a_number(string category) => Assert.Throws<DomainException>(() => Make(category: category));

    [Fact]
    public void The_language_is_a_code() => Assert.Throws<DomainException>(() => Make(language: "arabic!!"));

    [Fact]
    public void The_upload_session_is_kept_progressed_and_lost()
    {
        var video = Make();
        Assert.Null(video.SessionStarted("ref-1", 100));
        video.Progress(40);
        Assert.Equal(40, video.BytesUploaded);
        Assert.Throws<DomainException>(() => video.Progress(101));

        Assert.Equal("ref-1", video.SessionLost());
        Assert.Null(video.UploadSessionRef);
        Assert.Equal(0, video.BytesUploaded);
    }

    [Fact]
    public void A_changed_file_starts_the_upload_over_but_a_changed_title_does_not()
    {
        var video = Make();
        video.SessionStarted("ref-1", 100);
        video.Progress(50);

        video.Update(video.SourceRef, "عنوان آخر", [], VideoPrivacy.Public, false, null, "ar");
        Assert.Equal(50, video.BytesUploaded);
        video.Update("https://news.test/other.mp4", "عنوان آخر", [], VideoPrivacy.Public, false, null, "ar");
        Assert.Equal(0, video.BytesUploaded);
        Assert.Null(video.UploadSessionRef);
    }

    [Fact]
    public void Once_uploaded_it_holds_the_id_and_the_privacy_YouTube_gave_and_cannot_change()
    {
        var video = Make();
        video.SessionStarted("ref-1", 100);

        var old = video.Uploaded("dQw4w9WgXcQ", VideoPrivacy.Private, DateTimeOffset.UnixEpoch);

        Assert.Equal("ref-1", old);
        Assert.Equal("dQw4w9WgXcQ", video.VideoId);
        Assert.Null(video.UploadSessionRef);
        Assert.Throws<DomainException>(() => video.Update(video.SourceRef, "x", [], VideoPrivacy.Public, false, null, null));
        Assert.Throws<DomainException>(() => Make().Uploaded("<script>", VideoPrivacy.Public, DateTimeOffset.UnixEpoch));
    }

    [Theory]
    [InlineData(VideoPrivacy.Public, VideoPrivacy.Private, true)]
    [InlineData(VideoPrivacy.Unlisted, VideoPrivacy.Private, true)]
    [InlineData(VideoPrivacy.Public, VideoPrivacy.Public, false)]
    [InlineData(VideoPrivacy.Private, VideoPrivacy.Private, false)] // private was what was asked: nothing was held back
    [InlineData(VideoPrivacy.Public, VideoPrivacy.Unlisted, false)]
    public void Private_until_the_audit_is_when_YouTube_kept_private_what_was_meant_to_be_wider(VideoPrivacy asked, VideoPrivacy actual, bool expected)
    {
        var video = PostVideo.Create(Guid.NewGuid(), "https://news.test/v.mp4", "t", [], asked, false, null, null);
        video.Uploaded("dQw4w9WgXcQ", actual, DateTimeOffset.UnixEpoch);

        Assert.Equal(expected, video.PrivateUntilAudit);
    }

    [Fact]
    public void The_signature_changes_with_anything_an_approver_saw_besides_the_text()
    {
        var video = Make();
        var before = video.Signature;
        video.Update(video.SourceRef, video.Title, [], VideoPrivacy.Public, false, null, "ar");
        Assert.NotEqual(before, video.Signature);
    }
}

public class YouTubeEmbedTests
{
    [Theory]
    [InlineData("dQw4w9WgXcQ", true)]
    [InlineData("a-b_c1D2e3F", true)]
    [InlineData("short", false)]
    [InlineData("dQw4w9WgXcQx", false)]
    [InlineData("dQw4w9WgX<>", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_video_id_is_eleven_url_safe_characters(string? id, bool valid) => Assert.Equal(valid, YouTubeEmbed.IsVideoId(id));

    [Fact]
    public void The_links_use_the_privacy_enhanced_host_the_settings_name()
    {
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", YouTubeEmbed.WatchUrl("dQw4w9WgXcQ"));
        Assert.Equal("https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ", YouTubeEmbed.EmbedUrl("dQw4w9WgXcQ", "www.youtube-nocookie.com"));
        Assert.Equal("https://www.youtube.com/embed/dQw4w9WgXcQ", YouTubeEmbed.EmbedUrl("dQw4w9WgXcQ", " www.youtube.com/ "));
    }

    [Fact]
    public void The_snippet_encodes_the_title_so_it_cannot_break_out_of_its_attribute()
    {
        var html = YouTubeEmbed.Snippet("dQw4w9WgXcQ", "\"><script>alert(1)</script>", "www.youtube-nocookie.com");

        Assert.DoesNotContain("<script>", html);
        Assert.Contains("title=\"&quot;&gt;&lt;script&gt;", html);
        Assert.StartsWith("<iframe width=\"560\" height=\"315\"", html);
        Assert.Contains("allowfullscreen></iframe>", html);
        Assert.Contains("referrerpolicy=\"strict-origin-when-cross-origin\"", html);
    }
}

public class VideoSourceRulesTests
{
    private static SocialOptions Opts(string hosts = "") => new() { SiteBaseUrl = "https://news.test", ApiBaseUrl = "http://localhost:5080", YouTube = { SourceHosts = hosts } };

    [Theory]
    [InlineData("https://news.test/media/v.mp4", true)]
    [InlineData("https://NEWS.test/media/v.mp4", true)]
    [InlineData("http://localhost:5080/api/media/v.mp4", true)]
    [InlineData("https://evil.example/v.mp4", false)]
    [InlineData("https://news.test.evil.example/v.mp4", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("ftp://news.test/v.mp4", false)]
    [InlineData("/media/v.mp4", false)]
    public void Without_a_list_only_the_sites_own_hosts_are_allowed(string address, bool allowed) => Assert.Equal(allowed, VideoViews.SourceAllowed(address, Opts()));

    [Fact]
    public void A_list_replaces_the_defaults()
    {
        var o = Opts("media.example.com; cdn.example.com");
        Assert.True(VideoViews.SourceAllowed("https://cdn.example.com/a.mp4", o));
        Assert.False(VideoViews.SourceAllowed("https://news.test/a.mp4", o));
    }
}

public class YouTubeNetworkTests
{
    private sealed class NoClient : IYouTubeClient
    {
        public Task<NetworkOutcome<YouTubeChannel>> GetChannelAsync(string refreshToken, CancellationToken ct) => throw new NotSupportedException();
        public Task<NetworkOutcome<YouTubeUploaded>> UploadAsync(YouTubeUpload upload, CancellationToken ct) => throw new NotSupportedException();
        public Task<NetworkOutcome<bool>> DeleteAsync(string refreshToken, string videoId, CancellationToken ct) => throw new NotSupportedException();
        public Task<NetworkOutcome<PostStats>> GetStatsAsync(string refreshToken, string videoId, CancellationToken ct) => throw new NotSupportedException();
        public Task<NetworkOutcome<CommentBatch>> ListCommentsAsync(string refreshToken, string videoId, string? cursor, int max, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class NoSource : IVideoSource
    {
        public Task<NetworkOutcome<VideoFile>> OpenAsync(string sourceRef, long offset, CancellationToken ct) => throw new NotSupportedException();
    }

    [Fact]
    public void The_key_the_limit_and_the_count_are_YouTubes_own()
    {
        var network = new YouTubeNetwork(new NoClient(), new NoSource());

        Assert.Equal("youtube", network.Key);
        Assert.Equal(5000, network.Limit(false));
        // Arabic is two bytes a letter in UTF-8, and YouTube counts bytes; the link is part of the description.
        Assert.Equal(Encoding.UTF8.GetByteCount("مرحبا\n\nhttps://x.test/a"), network.Measure("مرحبا", "https://x.test/a"));
        Assert.True(network.Measure("مرحبا", "https://x.test/a") > "مرحبا".Length + "https://x.test/a".Length);
    }

    [Fact]
    public async Task A_post_without_a_video_is_refused_without_calling_YouTube()
    {
        var network = new YouTubeNetwork(new NoClient(), new NoSource());

        var result = await network.PublishAsync(new PublishRequest("t", "UC1", "text", "https://x.test", null, "ar"), default);

        Assert.Equal(NetworkErrorKind.Rejected, result.Error!.Kind);
    }

    [Fact]
    public void YouTube_is_one_of_the_networks_the_module_knows()
    {
        Assert.True(SocialNetworkKeys.IsKnown("youtube"));
        Assert.Contains("youtube", SocialNetworkKeys.All);
    }
}

public class YouTubeOAuthTests
{
    private static YouTubeOAuth Make(HttpMessageHandler handler) => new(new StubClients(handler),
        Options.Create(new SocialOptions { YouTube = { ClientId = "client-1", ClientSecret = "fake-client-secret", RedirectUri = "https://app.test/social/oauth/youtube", AuthorizeUrl = "https://auth.test/o", TokenUrl = "https://oauth.test/token" } }),
        new CapturingLogger<YouTubeOAuth>());

    [Fact]
    public void The_authorize_address_asks_for_offline_access_with_state_and_an_S256_challenge_and_never_the_secret()
    {
        var challenge = Pkce.Challenge(Pkce.NewVerifier());

        var url = Make(StubHandler.Json(HttpStatusCode.OK, "{}")).BuildAuthorizeUrl("state-1", challenge);

        Assert.StartsWith("https://auth.test/o?", url);
        Assert.Contains("state=state-1", url);
        Assert.Contains("code_challenge=" + challenge, url);
        Assert.Contains("code_challenge_method=S256", url);
        Assert.Contains("access_type=offline", url);
        Assert.Contains("prompt=consent", url);
        Assert.Contains("client_id=client-1", url);
        Assert.Contains("youtube.upload", url);
        Assert.DoesNotContain("fake-client-secret", url);
    }

    [Fact]
    public async Task The_code_exchange_posts_the_secret_and_verifier_in_the_body_and_returns_the_refresh_token()
    {
        var handler = StubHandler.Json(HttpStatusCode.OK, """{"access_token":"A","refresh_token":"R-1","expires_in":3599}""");

        var result = await Make(handler).ExchangeCodeAsync("the-code", "the-verifier", default);

        Assert.Equal("R-1", result.Value);
        var sent = Assert.Single(handler.Sent);
        Assert.Equal("https://oauth.test/token", sent.Uri.ToString());
        Assert.Contains("code=the-code", sent.Body);
        Assert.Contains("code_verifier=the-verifier", sent.Body);
        Assert.Contains("client_secret=fake-client-secret", sent.Body);
        Assert.Contains("grant_type=authorization_code", sent.Body);
    }

    [Fact]
    public async Task No_refresh_token_in_the_answer_is_refused_with_what_to_do()
    {
        var result = await Make(StubHandler.Json(HttpStatusCode.OK, """{"access_token":"A"}""")).ExchangeCodeAsync("c", "v", default);

        Assert.Equal(NetworkErrorKind.Rejected, result.Error!.Kind);
        Assert.Contains("refresh token", result.Error.Message);
    }

    [Fact]
    public async Task A_refused_code_is_rejected_and_google_being_down_is_unavailable_with_no_secret_in_the_message()
    {
        var refused = await Make(StubHandler.Json(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"the-code fake-client-secret"}""")).ExchangeCodeAsync("the-code", "v", default);
        var down = await Make(new DownHandler()).ExchangeCodeAsync("the-code", "v", default);

        Assert.Equal(NetworkErrorKind.Rejected, refused.Error!.Kind);
        Assert.DoesNotContain("fake-client-secret", refused.Error.Message);
        Assert.DoesNotContain("the-code", refused.Error.Message);
        Assert.Equal(NetworkErrorKind.Unavailable, down.Error!.Kind);
        Assert.DoesNotContain("oauth.test", down.Error.Message);
    }
}

public class HttpVideoSourceTests
{
    private static HttpVideoSource Make(Func<HttpRequestMessage, HttpResponseMessage> answer, int maxMb = 4096) =>
        new(new FnClients(answer), Options.Create(new SocialOptions { SiteBaseUrl = "https://news.test", YouTube = { MaxVideoMegabytes = maxMb } }));

    private sealed class FnClients(Func<HttpRequestMessage, HttpResponseMessage> answer) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Fn(answer), disposeHandler: true);
        private sealed class Fn(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage File(byte[] bytes, HttpStatusCode status = HttpStatusCode.OK, string type = "video/mp4")
    {
        var r = new HttpResponseMessage(status) { Content = new ByteArrayContent(bytes) };
        r.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(type);
        return r;
    }

    [Fact]
    public async Task A_whole_file_is_read_from_the_start()
    {
        var source = Make(_ => File([1, 2, 3, 4, 5]));

        var opened = await source.OpenAsync("https://news.test/v.mp4", 0, default);

        Assert.True(opened.Ok);
        await using var file = opened.Value!;
        Assert.Equal(5, file.Length);
        Assert.Equal("video/mp4", file.ContentType);
        var buffer = new byte[5];
        Assert.Equal(5, await file.Content.ReadAsync(buffer));
        Assert.Equal([1, 2, 3, 4, 5], buffer);
    }

    [Fact]
    public async Task A_server_that_honours_ranges_is_asked_for_the_rest_and_one_that_does_not_is_skipped_into()
    {
        long? asked = null;
        var ranged = Make(r =>
        {
            asked = r.Headers.Range?.Ranges.First().From;
            var reply = File([4, 5], HttpStatusCode.PartialContent);
            reply.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(3, 4, 5);
            return reply;
        });
        var plain = Make(_ => File([1, 2, 3, 4, 5]));

        await using var a = (await ranged.OpenAsync("https://news.test/v.mp4", 3, default)).Value!;
        await using var b = (await plain.OpenAsync("https://news.test/v.mp4", 3, default)).Value!;

        Assert.Equal(3, asked);
        Assert.Equal(5, a.Length);
        Assert.Equal(5, b.Length);
        var rest = new byte[2];
        Assert.Equal(2, await b.Content.ReadAsync(rest));
        Assert.Equal([4, 5], rest);
    }

    [Fact]
    public async Task A_host_not_allowed_a_redirect_a_missing_file_a_failing_server_and_a_too_big_one_are_refused()
    {
        var calls = 0;
        var notAllowed = await Make(_ => { calls++; return File([1]); }).OpenAsync("https://evil.example/v.mp4", 0, default);
        var redirect = await Make(_ => new HttpResponseMessage(HttpStatusCode.Found)).OpenAsync("https://news.test/v.mp4", 0, default);
        var missing = await Make(_ => new HttpResponseMessage(HttpStatusCode.NotFound)).OpenAsync("https://news.test/v.mp4", 0, default);
        var down = await Make(_ => new HttpResponseMessage(HttpStatusCode.BadGateway)).OpenAsync("https://news.test/v.mp4", 0, default);
        var big = await Make(_ => File(new byte[2 * 1024 * 1024]), maxMb: 1).OpenAsync("https://news.test/v.mp4", 0, default);

        Assert.Equal(0, calls); // nothing was fetched from a host that is not allowed
        Assert.Equal(NetworkErrorKind.Rejected, notAllowed.Error!.Kind);
        Assert.Equal(NetworkErrorKind.Rejected, redirect.Error!.Kind);
        Assert.Equal(NetworkErrorKind.Rejected, missing.Error!.Kind);
        Assert.Equal(NetworkErrorKind.Unavailable, down.Error!.Kind);
        Assert.Equal(NetworkErrorKind.Rejected, big.Error!.Kind);
    }
}
