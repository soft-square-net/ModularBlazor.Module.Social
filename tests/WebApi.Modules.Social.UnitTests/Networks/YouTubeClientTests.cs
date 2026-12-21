using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;
using soft.square.net.WebApi.Modules.Social.UnitTests.Support;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Networks;

/// <summary>What one request carried, for the assertions (the handler never opens a socket).</summary>
public sealed record YtRequest(HttpMethod Method, string Url, string? Authorization, string Body, long BodyBytes, string? ContentRange, string? UploadLength, string? UploadType);

/// <summary>Answers each request from a function and records it, with the headers the upload protocol uses.</summary>
public sealed class YtHandler(Func<YtRequest, HttpResponseMessage> answer) : HttpMessageHandler
{
    public List<YtRequest> Sent { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var bytes = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(ct);
        var sent = new YtRequest(request.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(),
            bytes.Length > 4000 ? "" : Encoding.UTF8.GetString(bytes), bytes.Length,
            request.Content?.Headers.ContentRange?.ToString(), request.Headers.TryGetValues("X-Upload-Content-Length", out var l) ? l.First() : null,
            request.Headers.TryGetValues("X-Upload-Content-Type", out var t) ? t.First() : null);
        Sent.Add(sent);
        return answer(sent);
    }

    public static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    public static HttpResponseMessage Session(string uri) { var r = Json(HttpStatusCode.OK, "{}"); r.Headers.Location = new Uri(uri); return r; }
    public static HttpResponseMessage Incomplete(long lastByte)
    {
        var r = new HttpResponseMessage((HttpStatusCode)308);
        if (lastByte >= 0) r.Headers.TryAddWithoutValidation("Range", $"bytes=0-{lastByte}");
        return r;
    }
}

public class YouTubeClientTests
{
    private const string Refresh = "REFRESH-SECRET-1";
    private const string Access = "ACCESS-SECRET-1";
    private const string ClientSecret = "fake-client-secret";
    private const string Session = "https://upload.test/session/SESSION-SECRET";
    private const string Token = """{"access_token":"ACCESS-SECRET-1","expires_in":3599,"token_type":"Bearer"}""";
    private const string Done = """{"id":"dQw4w9WgXcQ","status":{"privacyStatus":"public"}}""";

    private static (YouTubeClient Client, YtHandler Handler, CapturingLogger<YouTubeClient> Log) Make(Func<YtRequest, HttpResponseMessage> answer, int chunkMegabytes = 8)
    {
        var handler = new YtHandler(answer);
        var log = new CapturingLogger<YouTubeClient>();
        var options = new SocialOptions
        {
            YouTube = { ClientId = "client-1", ClientSecret = ClientSecret, RedirectUri = "https://app.test/social/oauth/youtube", TokenUrl = "https://oauth.test/token",
                ApiBaseUrl = "https://yt.test/youtube/v3", UploadUrl = "https://yt.test/upload/youtube/v3/videos", ChunkMegabytes = chunkMegabytes }
        };
        return (new YouTubeClient(new StubClients(handler), Options.Create(options), log), handler, log);
    }

    private static VideoPublish Meta(string? resume = null, Func<string, long, CancellationToken, Task>? started = null, Func<long, CancellationToken, Task>? progress = null,
        Func<CancellationToken, Task>? lost = null, VideoPrivacy privacy = VideoPrivacy.Public) =>
        new("https://news.test/v.mp4", "تقرير اليوم", ["أخبار", "تقرير"], privacy, false, "25", "ar", resume, started, progress, lost);

    private static YouTubeUpload Upload(VideoPublish meta, long size, List<long>? opened = null) =>
        new(Refresh, meta, "الوصف\n\nhttps://news.test/ar/story1", (offset, _) =>
        {
            opened?.Add(offset);
            return Task.FromResult(NetworkOutcome<VideoFile>.Success(new VideoFile(new MemoryStream(new byte[size - offset]), size, "video/mp4")));
        });

    private static HttpResponseMessage Route(YtRequest r, Func<YtRequest, HttpResponseMessage> rest) =>
        r.Url.StartsWith("https://oauth.test/token") ? YtHandler.Json(HttpStatusCode.OK, Token) : rest(r);

    // ---- channel

    [Fact]
    public async Task The_channel_is_read_with_a_short_lived_token_that_goes_in_the_header_never_in_the_address()
    {
        var (client, h, _) = Make(r => Route(r, _ => YtHandler.Json(HttpStatusCode.OK, """{"items":[{"id":"UC123","snippet":{"title":"قناة الأخبار"}}]}""")));

        var channel = await client.GetChannelAsync(Refresh, default);

        Assert.Equal(new YouTubeChannel("UC123", "قناة الأخبار"), channel.Value);
        var call = h.Sent.Last();
        Assert.Equal("Bearer " + Access, call.Authorization);
        Assert.Contains("mine=true", call.Url);
        Assert.All(h.Sent, s => { Assert.DoesNotContain(Refresh, s.Url); Assert.DoesNotContain(Access, s.Url); });
        var refreshCall = h.Sent.First();
        Assert.Contains("grant_type=refresh_token", refreshCall.Body);
        Assert.Contains("client_secret=" + ClientSecret, refreshCall.Body); // the secret travels in the body
    }

    [Fact]
    public async Task A_google_account_without_a_channel_is_refused_with_a_clear_message()
    {
        var (client, _, _) = Make(r => Route(r, _ => YtHandler.Json(HttpStatusCode.OK, """{"items":[]}""")));

        var channel = await client.GetChannelAsync(Refresh, default);

        Assert.Equal(NetworkErrorKind.Rejected, channel.Error!.Kind);
        Assert.Contains("no YouTube channel", channel.Error.Message);
    }

    [Fact]
    public async Task A_revoked_grant_is_a_token_failure_with_no_secret_in_the_message_or_the_log()
    {
        var (client, _, log) = Make(_ => YtHandler.Json(HttpStatusCode.BadRequest, $$"""{"error":"invalid_grant","error_description":"Token {{Refresh}} was revoked"}"""));

        var channel = await client.GetChannelAsync(Refresh, default);

        Assert.Equal(NetworkErrorKind.Token, channel.Error!.Kind);
        Assert.DoesNotContain(Refresh, channel.Error.Message);
        Assert.DoesNotContain(Refresh, log.All);
        Assert.DoesNotContain(ClientSecret, log.All);
    }

    [Fact]
    public async Task An_unreachable_google_is_unavailable_and_the_message_holds_no_address()
    {
        var client = new YouTubeClient(new StubClients(new DownHandler()), Options.Create(new SocialOptions { YouTube = { ClientId = "c", ClientSecret = ClientSecret, TokenUrl = "https://oauth.test/token?x=SECRET" } }),
            new CapturingLogger<YouTubeClient>());

        var channel = await client.GetChannelAsync(Refresh, default);

        Assert.Equal(NetworkErrorKind.Unavailable, channel.Error!.Kind);
        Assert.DoesNotContain("oauth.test", channel.Error.Message);
        Assert.DoesNotContain("SECRET", channel.Error.Message);
    }

    // ---- the resumable upload

    [Fact]
    public async Task A_small_video_starts_a_session_and_uploads_in_one_chunk()
    {
        string? sessionSeen = null; long? totalSeen = null;
        var (client, h, log) = Make(r => Route(r, x => x.Method == HttpMethod.Post ? YtHandler.Session(Session) : YtHandler.Json(HttpStatusCode.OK, Done)));
        var meta = Meta(started: (uri, total, _) => { sessionSeen = uri; totalSeen = total; return Task.CompletedTask; });

        var result = await client.UploadAsync(Upload(meta, 10), default);

        Assert.Equal(new YouTubeUploaded("dQw4w9WgXcQ", VideoPrivacy.Public), result.Value);
        Assert.Equal(Session, sessionSeen);
        Assert.Equal(10, totalSeen);
        var init = h.Sent.Single(s => s.Method == HttpMethod.Post && s.Url.Contains("uploadType=resumable"));
        Assert.Contains("part=snippet,status", init.Url);
        Assert.Equal("10", init.UploadLength);
        Assert.Equal("video/mp4", init.UploadType);
        Assert.Equal("Bearer " + Access, init.Authorization);
        using var body = System.Text.Json.JsonDocument.Parse(init.Body);
        var snippet = body.RootElement.GetProperty("snippet");
        Assert.Equal("تقرير اليوم", snippet.GetProperty("title").GetString());
        Assert.Equal("25", snippet.GetProperty("categoryId").GetString());
        Assert.Equal(2, snippet.GetProperty("tags").GetArrayLength());
        Assert.Equal("ar", snippet.GetProperty("defaultLanguage").GetString());
        Assert.Equal("public", body.RootElement.GetProperty("status").GetProperty("privacyStatus").GetString());
        Assert.False(body.RootElement.GetProperty("status").GetProperty("selfDeclaredMadeForKids").GetBoolean());
        var put = h.Sent.Single(s => s.Method == HttpMethod.Put);
        Assert.Equal(Session, put.Url);
        Assert.Equal("bytes 0-9/10", put.ContentRange);
        Assert.Equal(10, put.BodyBytes);
        Assert.DoesNotContain("SESSION-SECRET", log.All); // the session address is a capability: never logged
    }

    [Fact]
    public async Task A_large_video_goes_in_chunks_and_reports_what_YouTube_confirmed()
    {
        const long size = 5L * 1024 * 1024 + 1000; // 5 MiB and a bit: chunks of 1 MiB
        var progress = new List<long>();
        var step = 0;
        var (client, h, _) = Make(r => Route(r, x =>
        {
            if (x.Method == HttpMethod.Post) return YtHandler.Session(Session);
            step++;
            return step < 6 ? YtHandler.Incomplete(step * 1024L * 1024 - 1) : YtHandler.Json(HttpStatusCode.Created, Done);
        }), chunkMegabytes: 1);

        var result = await client.UploadAsync(Upload(Meta(progress: (b, _) => { progress.Add(b); return Task.CompletedTask; }), size), default);

        Assert.True(result.Ok);
        Assert.Equal([1048576L, 2097152, 3145728, 4194304, 5242880], progress);
        var puts = h.Sent.Where(s => s.Method == HttpMethod.Put).ToList();
        Assert.Equal("bytes 0-1048575/" + size, puts[0].ContentRange);
        Assert.Equal("bytes 1048576-2097151/" + size, puts[1].ContentRange);
        Assert.Equal($"bytes 5242880-{size - 1}/{size}", puts[5].ContentRange);
        Assert.Equal(1048576, puts[0].BodyBytes);
    }

    [Fact]
    public async Task A_resumed_upload_asks_where_it_stands_and_continues_from_there()
    {
        const long size = 3L * 1024 * 1024;
        var opened = new List<long>();
        var (client, h, _) = Make(r => Route(r, x => x.ContentRange?.StartsWith("bytes */") == true
            ? YtHandler.Incomplete(1048575) // YouTube has the first MiB
            : YtHandler.Json(HttpStatusCode.OK, Done)), chunkMegabytes: 8);

        var result = await client.UploadAsync(Upload(Meta(resume: Session), size, opened), default);

        Assert.True(result.Ok);
        var ask = h.Sent.First(s => s.Method == HttpMethod.Put);
        Assert.Equal($"bytes */{size}", ask.ContentRange);
        Assert.Equal(0, ask.BodyBytes);
        Assert.Contains(1048576L, opened); // the file was opened at the confirmed offset
        var rest = h.Sent.Last(s => s.Method == HttpMethod.Put);
        Assert.Equal($"bytes 1048576-{size - 1}/{size}", rest.ContentRange);
        Assert.DoesNotContain(h.Sent, s => s.Method == HttpMethod.Post && s.Url.Contains("resumable")); // no second session
    }

    [Fact]
    public async Task A_session_YouTube_no_longer_knows_is_dropped_and_the_upload_starts_again()
    {
        var lost = 0; var started = 0;
        var (client, h, _) = Make(r => Route(r, x =>
        {
            if (x.Method == HttpMethod.Post) return YtHandler.Session("https://upload.test/session/NEW");
            return x.Url.EndsWith("SESSION-SECRET") && x.ContentRange?.StartsWith("bytes */") == true ? YtHandler.Json(HttpStatusCode.NotFound, "{}") : YtHandler.Json(HttpStatusCode.OK, Done);
        }));

        var result = await client.UploadAsync(Upload(Meta(resume: Session, started: (_, _, _) => { started++; return Task.CompletedTask; }, lost: _ => { lost++; return Task.CompletedTask; }), 10), default);

        Assert.True(result.Ok);
        Assert.Equal(1, lost);
        Assert.Equal(1, started);
        Assert.Equal("https://upload.test/session/NEW", h.Sent.Last(s => s.Method == HttpMethod.Put).Url);
    }

    [Fact]
    public async Task A_session_that_expires_in_the_middle_is_forgotten_and_the_next_try_starts_again()
    {
        var lost = 0;
        var (client, _, _) = Make(r => Route(r, x => x.Method == HttpMethod.Post ? YtHandler.Session(Session) : YtHandler.Json(HttpStatusCode.NotFound, "{}")));

        var result = await client.UploadAsync(Upload(Meta(lost: _ => { lost++; return Task.CompletedTask; }), 10), default);

        Assert.Equal(NetworkErrorKind.Unavailable, result.Error!.Kind);
        Assert.Equal(1, lost);
    }

    [Theory]
    [InlineData("""{"id":"dQw4w9WgXcQ","status":{"privacyStatus":"private"}}""", VideoPrivacy.Private)]
    [InlineData("""{"id":"dQw4w9WgXcQ","status":{"privacyStatus":"unlisted"}}""", VideoPrivacy.Unlisted)]
    [InlineData("""{"id":"dQw4w9WgXcQ"}""", VideoPrivacy.Private)] // nothing said: never claim a wider privacy than YouTube confirmed
    public async Task The_privacy_is_what_YouTube_says_not_what_was_asked(string response, VideoPrivacy expected)
    {
        var (client, _, _) = Make(r => Route(r, x => x.Method == HttpMethod.Post ? YtHandler.Session(Session) : YtHandler.Json(HttpStatusCode.OK, response)));

        var result = await client.UploadAsync(Upload(Meta(privacy: VideoPrivacy.Public), 10), default);

        Assert.Equal(expected, result.Value!.Privacy);
    }

    [Fact]
    public async Task A_finished_upload_without_a_usable_video_id_is_not_taken_as_done()
    {
        var (client, _, _) = Make(r => Route(r, x => x.Method == HttpMethod.Post ? YtHandler.Session(Session) : YtHandler.Json(HttpStatusCode.OK, """{"id":"<script>"}""")));

        var result = await client.UploadAsync(Upload(Meta(), 10), default);

        Assert.Equal(NetworkErrorKind.Unavailable, result.Error!.Kind);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "quotaExceeded", NetworkErrorKind.RateLimited)]
    [InlineData(HttpStatusCode.Forbidden, "uploadLimitExceeded", NetworkErrorKind.RateLimited)]
    [InlineData(HttpStatusCode.Forbidden, "insufficientPermissions", NetworkErrorKind.Token)]
    [InlineData(HttpStatusCode.Unauthorized, "authError", NetworkErrorKind.Token)]
    [InlineData(HttpStatusCode.BadRequest, "invalidTitle", NetworkErrorKind.Rejected)]
    [InlineData(HttpStatusCode.InternalServerError, "backendError", NetworkErrorKind.Unavailable)]
    public async Task YouTubes_errors_are_sorted_into_what_to_do_next(HttpStatusCode status, string reason, NetworkErrorKind expected)
    {
        var (client, _, _) = Make(r => Route(r, _ => YtHandler.Json(status, "{\"error\":{\"code\":" + (int)status + ",\"message\":\"Bad " + Access + " request\",\"errors\":[{\"reason\":\"" + reason + "\"}]}}")));

        var result = await client.UploadAsync(Upload(Meta(), 10), default);

        Assert.Equal(expected, result.Error!.Kind);
        Assert.DoesNotContain(Access, result.Error.Message);
        if (expected == NetworkErrorKind.RateLimited) Assert.True(result.Error.RetryAfter >= TimeSpan.FromHours(1));
    }

    [Fact]
    public async Task A_dropped_connection_in_the_middle_is_unavailable_and_keeps_the_session_for_the_retry()
    {
        var (client, _, log) = Make(r => Route(r, x => x.Method == HttpMethod.Post ? YtHandler.Session(Session) : throw new HttpRequestException("reset " + Session)));
        var lost = 0;

        var result = await client.UploadAsync(Upload(Meta(lost: _ => { lost++; return Task.CompletedTask; }), 10), default);

        Assert.Equal(NetworkErrorKind.Unavailable, result.Error!.Kind);
        Assert.Equal(0, lost); // not lost: only the connection failed
        Assert.DoesNotContain("SESSION-SECRET", result.Error.Message);
        Assert.DoesNotContain("SESSION-SECRET", log.All);
    }

    [Fact]
    public async Task An_empty_file_or_an_unreadable_one_is_refused_before_anything_is_sent_to_upload()
    {
        var (client, h, _) = Make(r => Route(r, _ => YtHandler.Json(HttpStatusCode.OK, "{}")));
        var empty = new YouTubeUpload(Refresh, Meta(), "d", (_, _) => Task.FromResult(NetworkOutcome<VideoFile>.Success(new VideoFile(new MemoryStream(), 0, "video/mp4"))));
        var missing = new YouTubeUpload(Refresh, Meta(), "d", (_, _) => Task.FromResult(NetworkOutcome<VideoFile>.Fail(NetworkErrorKind.Rejected, "The video file was not found.")));

        var e = await client.UploadAsync(empty, default);
        var m = await client.UploadAsync(missing, default);

        Assert.Equal(NetworkErrorKind.Rejected, e.Error!.Kind);
        Assert.Equal(NetworkErrorKind.Rejected, m.Error!.Kind);
        Assert.DoesNotContain(h.Sent, s => s.Url.Contains("/upload/"));
    }

    // ---- delete

    [Fact]
    public async Task A_video_is_deleted_by_its_id_and_a_bad_id_never_leaves_the_module()
    {
        var (client, h, _) = Make(r => Route(r, _ => new HttpResponseMessage(HttpStatusCode.NoContent)));

        var ok = await client.DeleteAsync(Refresh, "dQw4w9WgXcQ", default);
        var bad = await client.DeleteAsync(Refresh, "../../channels", default);

        Assert.True(ok.Value);
        Assert.Equal(HttpMethod.Delete, h.Sent.Last().Method);
        Assert.EndsWith("/videos?id=dQw4w9WgXcQ", h.Sent.Last().Url);
        Assert.Equal(NetworkErrorKind.Rejected, bad.Error!.Kind);
        Assert.Equal(2, h.Sent.Count); // the token call and the delete: the bad id sent nothing
    }
}
