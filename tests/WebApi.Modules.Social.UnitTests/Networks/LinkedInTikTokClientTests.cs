using System.Net;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;
using soft.square.net.WebApi.Modules.Social.UnitTests.Support;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Networks;

/// <summary>Resolves the app a test names: the platform's (from the options) or a fixed own app.</summary>
internal sealed class FixedApp(string clientId, string secret) : IAppCredentials
{
    public Task<AppCredential?> ResolveAsync(string network, CancellationToken ct) => Task.FromResult<AppCredential?>(new AppCredential(clientId, secret, true));
}

public class LinkedInClientTests
{
    private const string Refresh = "LI-REFRESH-SECRET";
    private const string Access = "LI-ACCESS-SECRET";
    private const string Secret = "li-client-secret";

    private static (LinkedInClient Client, StubHandler Handler, CredentialRotation Rotation, CapturingLogger<LinkedInClient> Log) Make(Func<SentRequest, HttpResponseMessage> api, string? newRefresh = null)
    {
        var handler = new StubHandler(r => r.Uri.ToString().StartsWith("https://li-token.test")
            ? StubHandler.Reply(HttpStatusCode.OK, "{\"access_token\":\"" + Access + "\"" + (newRefresh is null ? "" : ",\"refresh_token\":\"" + newRefresh + "\"") + "}")
            : api(r));
        var rotation = new CredentialRotation();
        var log = new CapturingLogger<LinkedInClient>();
        var options = new SocialOptions { LinkedIn = { ClientId = "li-client", ClientSecret = Secret, TokenUrl = "https://li-token.test/token", ApiBaseUrl = "https://li-api.test/rest", ApiVersion = "209901" } };
        return (new LinkedInClient(new StubClients(handler), Options.Create(options), rotation, log, new FixedApp("li-client", Secret)), handler, rotation, log);
    }

    [Fact]
    public async Task A_post_gets_an_access_token_posts_an_article_with_the_version_headers_and_reads_the_id_from_the_header_only()
    {
        var (client, h, rotation, _) = Make(_ =>
        {
            var reply = StubHandler.Reply(HttpStatusCode.Created, "");
            reply.Headers.Add("x-restli-id", "urn:li:share:7000000000000000001");
            return reply;
        });

        var result = await client.PostAsync(Refresh, "5001", "نص", "https://news.test/a", "عنوان", default);

        Assert.Equal("urn:li:share:7000000000000000001", result.Value);
        Assert.Null(rotation.Take()); // no new refresh token came back: nothing to save
        Assert.Contains("refresh_token=" + Refresh, h.Sent[0].Body);
        var post = h.Sent[1];
        Assert.Equal("Bearer " + Access, post.Authorization);
        Assert.Equal("209901", post.ApiVersion);
        Assert.Equal("https://li-api.test/rest/posts", post.Uri.ToString());
        Assert.Contains("urn:li:organization:5001", post.Body);
        Assert.Contains("\"source\":\"https://news.test/a\"", post.Body);
        Assert.DoesNotContain(Access, post.Uri.ToString());
    }

    [Fact]
    public async Task A_new_refresh_token_is_handed_on_and_organizations_are_listed_by_urn_with_their_names()
    {
        var (client, _, rotation, _) = Make(r => r.Uri.AbsolutePath.EndsWith("/organizationAcls")
            ? StubHandler.Reply(HttpStatusCode.OK, """{"elements":[{"organization":"urn:li:organization:5001"},{"organization":"urn:li:organization:5002"},{"organization":"urn:li:person:9"}]}""")
            : StubHandler.Reply(HttpStatusCode.OK, r.Uri.AbsolutePath.EndsWith("5001") ? """{"localizedName":"شركة"}""" : "{}"), newRefresh: "LI-REFRESH-2");

        var orgs = (await client.ListOrganizationsAsync(Refresh, default)).Value!;

        Assert.Equal([("5001", "شركة"), ("5002", "Organization 5002")], orgs.Select(o => (o.Id, o.Name)));
        Assert.Equal("LI-REFRESH-2", rotation.Take());
    }

    [Theory]
    [InlineData(401, NetworkErrorKind.Token)]
    [InlineData(403, NetworkErrorKind.Rejected)]
    [InlineData(429, NetworkErrorKind.RateLimited)]
    [InlineData(503, NetworkErrorKind.Unavailable)]
    [InlineData(422, NetworkErrorKind.Rejected)]
    public async Task Failures_are_told_apart(int status, NetworkErrorKind kind)
    {
        var (client, _, _, _) = Make(_ => StubHandler.Reply((HttpStatusCode)status, "{\"message\":\"nope " + Access + "\"}"));
        var result = await client.PostAsync(Refresh, "5001", "t", "https://news.test/a", "t", default);
        Assert.Equal(kind, result.Error!.Kind);
        Assert.DoesNotContain(Access, result.Error.Message);
    }

    [Fact]
    public async Task A_refused_refresh_token_is_a_token_error_without_any_secret_and_ids_are_checked()
    {
        var handler = new StubHandler(_ => StubHandler.Reply(HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\",\"error_description\":\"" + Refresh + " " + Secret + "\"}"));
        var log = new CapturingLogger<LinkedInClient>();
        var client = new LinkedInClient(new StubClients(handler), Options.Create(new SocialOptions { LinkedIn = { TokenUrl = "https://li-token.test/t" } }), new CredentialRotation(), log, new FixedApp("c", Secret));

        var result = await client.PostAsync(Refresh, "5001", "t", "https://news.test/a", "t", default);

        Assert.Equal(NetworkErrorKind.Token, result.Error!.Kind);
        Assert.DoesNotContain(Refresh, result.Error.Message + log.All);
        Assert.DoesNotContain(Secret, result.Error.Message + log.All);
        Assert.Equal(NetworkErrorKind.Rejected, (await client.PostAsync(Refresh, "5001/../x", "t", "l", "t", default)).Error!.Kind);
        Assert.Equal(NetworkErrorKind.Rejected, (await client.DeleteAsync(Refresh, "urn:li:share:../1", default)).Error!.Kind);
        Assert.True(LinkedInClient.IsPostUrn("urn:li:ugcPost:123"));
        Assert.False(LinkedInClient.IsPostUrn("urn:li:person:123"));
    }

    [Fact]
    public void Characters_that_mean_something_in_LinkedIn_text_are_escaped()
    {
        Assert.Equal("a \\@b \\#c \\(d\\) \\_e\\_ \\*f\\* \\~ \\| \\\\ \\{x\\} \\[y\\] \\<z\\>", LinkedInNetwork.Escape("a @b #c (d) _e_ *f* ~ | \\ {x} [y] <z>"));
        Assert.Equal("عاجل: خبر", LinkedInNetwork.Escape("عاجل: خبر"));
    }

    [Fact]
    public async Task The_sign_in_asks_for_the_app_and_the_exchange_needs_a_refresh_token()
    {
        var handler = StubHandler.Json(HttpStatusCode.OK, """{"access_token":"A"}""");
        var oauth = new LinkedInOAuth(new StubClients(handler), Options.Create(new SocialOptions { LinkedIn = { RedirectUri = "https://app.test/li", TokenUrl = "https://li-token.test/t" } }),
            new CapturingLogger<LinkedInOAuth>(), new FixedApp("own-client", Secret));

        var url = await oauth.BuildAuthorizeUrlAsync("st", default);
        Assert.Contains("client_id=own-client", url);
        Assert.DoesNotContain(Secret, url);
        var result = await oauth.ExchangeCodeAsync("c", default);
        Assert.Contains("refresh token", result.Error!.Message);
        Assert.Contains("client_secret=" + Secret, handler.Sent.Single().Body); // in the POST body, never in an address
    }
}

public class TikTokClientTests
{
    private const string Refresh = "TT-REFRESH-SECRET";
    private const string Access = "TT-ACCESS-SECRET";
    private const string Secret = "tt-client-secret";
    private const long MiB = 1024 * 1024;

    private static (TikTokClient Client, StubHandler Handler, CredentialRotation Rotation, CapturingLogger<TikTokClient> Log) Make(Func<SentRequest, HttpResponseMessage> api, bool audited = false, string? newRefresh = "TT-REFRESH-2")
    {
        var handler = new StubHandler(r => r.Uri.ToString().StartsWith("https://tt-token.test")
            ? StubHandler.Reply(HttpStatusCode.OK, "{\"access_token\":\"" + Access + "\"" + (newRefresh is null ? "" : ",\"refresh_token\":\"" + newRefresh + "\"") + "}")
            : api(r));
        var rotation = new CredentialRotation();
        var log = new CapturingLogger<TikTokClient>();
        var options = new SocialOptions { TikTok = { ClientId = "tt-client", ClientSecret = Secret, TokenUrl = "https://tt-token.test/token", ApiBaseUrl = "https://tt-api.test/v2", Audited = audited, ChunkMegabytes = 5, StatusPollSeconds = 0, StatusPollAttempts = 3 } };
        return (new TikTokClient(new StubClients(handler), Options.Create(options), rotation, log, new FixedApp("tt-client", Secret)), handler, rotation, log);
    }

    private static TikTokPost Post(long size, bool isPrivate = false, Func<long, CancellationToken, Task>? progress = null) =>
        new(Refresh, "caption", isPrivate, (offset, _) => Task.FromResult(NetworkOutcome<VideoFile>.Success(new VideoFile(new MemoryStream(new byte[size]), size, "video/mp4"))), progress);

    private static HttpResponseMessage Ok(string json) => StubHandler.Reply(HttpStatusCode.OK, json);

    private static Func<SentRequest, HttpResponseMessage> Server(string status = "PUBLISH_COMPLETE", int pending = 0)
    {
        var looks = 0;
        return r => r.Uri.AbsolutePath switch
        {
            var p when p.EndsWith("/video/init/") => Ok("""{"data":{"publish_id":"pub-1","upload_url":"https://tt-upload.test/up/1"},"error":{"code":"ok"}}"""),
            var p when p.StartsWith("/up/") => StubHandler.Reply(HttpStatusCode.Created, ""),
            var p when p.EndsWith("/status/fetch/") => Ok(++looks <= pending ? """{"data":{"status":"PROCESSING_UPLOAD"},"error":{"code":"ok"}}"""
                : "{\"data\":{\"status\":\"" + status + "\",\"fail_reason\":\"file_format_check_failed\",\"publicaly_available_post_id\":[7600000000000000001]},\"error\":{\"code\":\"ok\"}}"),
            _ => Ok("{}")
        };
    }

    [Fact]
    public async Task A_small_video_is_one_chunk_with_the_token_in_headers_and_an_unaudited_client_is_forced_private()
    {
        var (client, h, rotation, _) = Make(Server());
        var progressed = new List<long>();

        var result = await client.PostVideoAsync(Post(1000, isPrivate: false, progress: (b, _) => { progressed.Add(b); return Task.CompletedTask; }), default);

        Assert.Equal(("pub-1", "7600000000000000001", true), (result.Value!.PublishId, result.Value.PostId, result.Value.ForcedPrivate));
        Assert.Equal("TT-REFRESH-2", rotation.Take()); // TikTok may replace the refresh token
        var init = h.Sent.Single(s => s.Uri.AbsolutePath.EndsWith("/video/init/"));
        Assert.Equal("Bearer " + Access, init.Authorization);
        Assert.Contains("\"privacy_level\":\"SELF_ONLY\"", init.Body); // asked public, sent private: the client is not audited
        Assert.Contains("\"total_chunk_count\":1", init.Body);
        var put = h.Sent.Single(s => s.Method == HttpMethod.Put);
        Assert.Equal("bytes 0-999/1000", put.ContentRange);
        Assert.Null(put.Authorization); // the upload address carries its own authority: no token is sent to it
        Assert.Equal([1000L], progressed);
        Assert.DoesNotContain(Access, string.Join("|", h.Sent.Select(s => s.Uri)));
    }

    [Fact]
    public async Task An_audited_client_keeps_the_privacy_asked_and_a_big_video_goes_in_chunks_with_the_remainder_in_the_last()
    {
        var (client, h, _, _) = Make(Server(), audited: true);

        var result = await client.PostVideoAsync(Post(11 * MiB), default);

        Assert.False(result.Value!.ForcedPrivate);
        Assert.Contains("\"privacy_level\":\"PUBLIC_TO_EVERYONE\"", h.Sent.Single(s => s.Uri.AbsolutePath.EndsWith("/video/init/")).Body);
        Assert.Contains("\"total_chunk_count\":2", h.Sent.Single(s => s.Uri.AbsolutePath.EndsWith("/video/init/")).Body);
        var ranges = h.Sent.Where(s => s.Method == HttpMethod.Put).Select(s => s.ContentRange).ToList();
        Assert.Equal([$"bytes 0-{5 * MiB - 1}/{11 * MiB}", $"bytes {5 * MiB}-{11 * MiB - 1}/{11 * MiB}"], ranges);
    }

    [Fact]
    public async Task The_status_is_looked_at_until_it_is_done_a_failure_is_a_rejection_and_a_slow_one_is_a_wait_that_warns_of_a_repeat()
    {
        var (slow, _, _, _) = Make(Server(pending: 1));
        Assert.True((await slow.PostVideoAsync(Post(100), default)).Ok);

        var (failed, _, _, _) = Make(Server(status: "FAILED"));
        var rejected = await failed.PostVideoAsync(Post(100), default);
        Assert.Equal(NetworkErrorKind.Rejected, rejected.Error!.Kind);
        Assert.Contains("file_format_check_failed", rejected.Error.Message);

        var (stuck, _, _, _) = Make(Server(pending: 99));
        var waiting = await stuck.PostVideoAsync(Post(100), default);
        Assert.Equal(NetworkErrorKind.Unavailable, waiting.Error!.Kind);
        Assert.Contains("before trying again", waiting.Error.Message);
    }

    [Theory]
    [InlineData(401, """{"error":{"code":"access_token_invalid","message":"x"}}""", NetworkErrorKind.Token)]
    [InlineData(200, """{"error":{"code":"access_token_invalid","message":"x"}}""", NetworkErrorKind.Token)]
    [InlineData(429, """{"error":{"code":"rate_limit_exceeded","message":"x"}}""", NetworkErrorKind.RateLimited)]
    [InlineData(200, """{"error":{"code":"spam_risk_too_many_posts","message":"x"}}""", NetworkErrorKind.RateLimited)]
    [InlineData(200, """{"error":{"code":"unaudited_client_can_only_post_to_private_accounts","message":"x"}}""", NetworkErrorKind.Rejected)]
    [InlineData(503, """{}""", NetworkErrorKind.Unavailable)]
    public async Task Errors_are_told_apart_even_when_TikTok_answers_200(int status, string body, NetworkErrorKind kind)
    {
        var (client, _, _, _) = Make(_ => StubHandler.Reply((HttpStatusCode)status, body));
        var result = await client.PostVideoAsync(Post(100), default);
        Assert.Equal(kind, result.Error!.Kind);
    }

    [Fact]
    public async Task A_refused_refresh_token_is_a_token_error_without_a_secret_and_the_upload_address_must_be_https()
    {
        var handler = new StubHandler(_ => StubHandler.Reply(HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\",\"error_description\":\"" + Refresh + Secret + "\"}"));
        var log = new CapturingLogger<TikTokClient>();
        var client = new TikTokClient(new StubClients(handler), Options.Create(new SocialOptions { TikTok = { TokenUrl = "https://tt-token.test/t" } }), new CredentialRotation(), log, new FixedApp("c", Secret));
        var refused = await client.GetUserAsync(Refresh, default);
        Assert.Equal(NetworkErrorKind.Token, refused.Error!.Kind);
        Assert.DoesNotContain(Refresh + Secret, refused.Error.Message + log.All);

        var (plain, _, _, _) = Make(r => r.Uri.AbsolutePath.EndsWith("/video/init/") ? Ok("""{"data":{"publish_id":"p","upload_url":"http://evil.test/up"},"error":{"code":"ok"}}""") : Ok("{}"));
        Assert.Equal(NetworkErrorKind.Unavailable, (await plain.PostVideoAsync(Post(100), default)).Error!.Kind);
    }

    [Fact]
    public async Task The_user_is_read_and_the_sign_in_uses_the_client_key_with_PKCE()
    {
        var (client, _, _, _) = Make(_ => Ok("""{"data":{"user":{"open_id":"open-9","display_name":"newsroom"}},"error":{"code":"ok"}}"""));
        var user = (await client.GetUserAsync(Refresh, default)).Value!;
        Assert.Equal(("open-9", "newsroom"), (user.OpenId, user.DisplayName));

        var handler = StubHandler.Json(HttpStatusCode.OK, """{"access_token":"A","refresh_token":"R-NEW"}""");
        var oauth = new TikTokOAuth(new StubClients(handler), Options.Create(new SocialOptions { TikTok = { RedirectUri = "https://app.test/tt", TokenUrl = "https://tt-token.test/t" } }), new CapturingLogger<TikTokOAuth>(), new FixedApp("own-key", Secret));
        var url = await oauth.BuildAuthorizeUrlAsync("st", "challenge", default);
        Assert.Contains("client_key=own-key", url);
        Assert.Contains("code_challenge_method=S256", url);
        Assert.DoesNotContain(Secret, url);
        Assert.Equal("R-NEW", (await oauth.ExchangeCodeAsync("c", "v", default)).Value);
        Assert.Contains("code_verifier=v", handler.Sent.Single().Body);
    }

    [Fact]
    public async Task The_network_forces_private_when_the_client_is_unaudited_and_cannot_delete()
    {
        var client = new FakePosted();
        var net = new TikTokNetwork(client, new FakeSource(), Options.Create(new SocialOptions { TikTok = { Audited = false } }));
        var video = new VideoPublish("https://news.test/v.mp4", "t", [], VideoPrivacy.Public, false, "25", "ar", null);

        var published = await net.PublishAsync(new PublishRequest(Refresh, "", "نص", "https://news.test/a", null, "ar", video), default);

        Assert.Equal(VideoPrivacy.Private, published.Value!.ActualPrivacy);
        Assert.False(client.LastWasPrivate); // the network asks for what the post says; the client forces private (see the client test) and reports it
        Assert.Equal(NetworkErrorKind.Rejected, (await net.DeleteAsync(new DeleteRequest(Refresh, "", "1"), default)).Error!.Kind);
        Assert.Equal(NetworkErrorKind.Rejected, (await net.PublishAsync(new PublishRequest(Refresh, "", "t", "l", null, null), default)).Error!.Kind); // no video
        Assert.True(net.RotatesCredential);
    }

    private sealed class FakePosted : ITikTokClient
    {
        public bool LastWasPrivate;
        public Task<NetworkOutcome<TikTokUser>> GetUserAsync(string refreshToken, CancellationToken ct) => throw new NotSupportedException();
        public Task<NetworkOutcome<TikTokPosted>> PostVideoAsync(TikTokPost post, CancellationToken ct)
        {
            LastWasPrivate = post.Private;
            return Task.FromResult(NetworkOutcome<TikTokPosted>.Success(new TikTokPosted("p", "1", null, ForcedPrivate: true)));
        }
    }

    private sealed class FakeSource : IVideoSource
    {
        public Task<NetworkOutcome<VideoFile>> OpenAsync(string sourceRef, long offset, CancellationToken ct) => throw new NotSupportedException();
    }
}

public class OwnAppClientTests
{
    [Fact]
    public async Task X_and_YouTube_use_the_resolved_own_app_for_the_token_calls_and_the_platform_app_without_a_resolver()
    {
        var handler = StubHandler.Json(HttpStatusCode.OK, """{"access_token":"A","refresh_token":"R2"}""");
        var options = Options.Create(new SocialOptions
        {
            X = { ClientId = "platform-x", ClientSecret = "platform-xs", RedirectUri = "https://app.test/x", TokenUrl = "https://x-token.test/t" },
            YouTube = { ClientId = "platform-y", ClientSecret = "platform-ys", RedirectUri = "https://app.test/y", TokenUrl = "https://y-token.test/t" }
        });
        var own = new FixedApp("own-id", "own-secret");

        _ = await new XOAuth(new StubClients(handler), options, new CapturingLogger<XOAuth>(), own).ExchangeCodeAsync("c", "v", default);
        _ = await new XOAuth(new StubClients(handler), options, new CapturingLogger<XOAuth>()).ExchangeCodeAsync("c", "v", default);
        _ = await new YouTubeOAuth(new StubClients(handler), options, new CapturingLogger<YouTubeOAuth>(), own).ExchangeCodeAsync("c", "v", default);
        _ = await new YouTubeOAuth(new StubClients(handler), options, new CapturingLogger<YouTubeOAuth>()).ExchangeCodeAsync("c", "v", default);

        var basic = (string a) => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(a.Replace("Basic ", "")));
        Assert.Equal("own-id:own-secret", basic(handler.Sent[0].Authorization!));
        Assert.Equal("platform-x:platform-xs", basic(handler.Sent[1].Authorization!));
        Assert.Contains("client_id=own-id", handler.Sent[2].Body);
        Assert.Contains("client_secret=own-secret", handler.Sent[2].Body);
        Assert.Contains("client_id=platform-y", handler.Sent[3].Body);

        // The authorize address takes the own client id; without one it is the platform's.
        var xo = new XOAuth(new StubClients(handler), options, new CapturingLogger<XOAuth>());
        Assert.Contains("client_id=own-id", xo.BuildAuthorizeUrl("s", "c", "own-id"));
        Assert.Contains("client_id=platform-x", xo.BuildAuthorizeUrl("s", "c"));
    }

    [Fact]
    public void The_platform_resolver_reads_the_settings_and_gives_nothing_for_an_unset_or_unknown_network()
    {
        var o = new SocialOptions { LinkedIn = { ClientId = "a", ClientSecret = "b" } };
        Assert.Equal(("a", "b", false), AppCredentials.Platform("linkedin", o) is { } c ? (c.ClientId, c.ClientSecret, c.TenantOwned) : default);
        Assert.Null(AppCredentials.Platform("tiktok", o));
        Assert.Null(AppCredentials.Platform("facebook", o));
    }
}
