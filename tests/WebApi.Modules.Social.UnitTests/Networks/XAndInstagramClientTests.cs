using System.Net;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;
using soft.square.net.WebApi.Modules.Social.UnitTests.Support;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Networks;

public class XTextCounterTests
{
    [Theory]
    [InlineData("hello", 5)]
    [InlineData("مرحبا بكم", 9)]             // Arabic is inside U+0000-U+10FF: weight 1
    [InlineData("汉字", 4)]                    // CJK weighs 2
    [InlineData("😀", 2)]                      // an emoji (one code point) weighs 2
    [InlineData("a\nb", 3)]                    // a line break weighs 1
    [InlineData("see https://example.com/a/very/long/path?x=1 now", 4 + 23 + 4)] // a URL weighs 23 whatever its length
    [InlineData("ahttps://not-a-link", 19)]   // not at a word start: ordinary text
    [InlineData("", 0)]
    public void Weighted_length(string text, int expected) => Assert.Equal(expected, XTextCounter.Count(text));

    [Fact]
    public void The_link_the_module_adds_is_a_line_break_and_a_url() =>
        Assert.Equal(5 + 1 + 23, XTextCounter.Measure("hello", "https://news.test/ar/story1?utm_source=x"));

    [Fact]
    public void The_network_uses_only_this_counter()
    {
        var net = new XNetwork(new NoX(), new NoSource(), Options.Create(new SocialOptions()));
        Assert.Equal(XTextCounter.Limit, net.Limit(true));
        Assert.Equal(XTextCounter.Measure("نص", "https://x.test/a"), net.Measure("نص", "https://x.test/a"));
    }

    private sealed class NoX : IXClient
    {
        public Task<NetworkOutcome<XUser>> GetMeAsync(string refreshToken, CancellationToken ct) => throw new NotSupportedException();
        public Task<NetworkOutcome<string>> PostAsync(XPost post, CancellationToken ct) => throw new NotSupportedException();
        public Task<NetworkOutcome<bool>> DeleteAsync(string refreshToken, string postId, CancellationToken ct) => throw new NotSupportedException();
        public Task<NetworkOutcome<PostStats>> GetStatsAsync(string refreshToken, string postId, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class NoSource : IVideoSource
    {
        public Task<NetworkOutcome<VideoFile>> OpenAsync(string sourceRef, long offset, CancellationToken ct) => throw new NotSupportedException();
    }
}

public class XClientTests
{
    private const string Refresh = "REFRESH-SECRET-1";
    private const string Access = "ACCESS-SECRET-1";
    private const string Secret = "fake-x-secret";

    private static (XClient Client, StubHandler Handler, CredentialRotation Rotation, CapturingLogger<XClient> Log) Make(Func<SentRequest, HttpResponseMessage> api, string newRefresh = "REFRESH-SECRET-2")
    {
        var handler = new StubHandler(r => r.Uri.ToString().StartsWith("https://x-token.test")
            ? StubHandler.Reply(HttpStatusCode.OK, $$"""{"access_token":"{{Access}}","refresh_token":"{{newRefresh}}","expires_in":7200}""")
            : api(r));
        var rotation = new CredentialRotation();
        var log = new CapturingLogger<XClient>();
        var options = new SocialOptions { X = { ClientId = "x-client", ClientSecret = Secret, TokenUrl = "https://x-token.test/token", ApiBaseUrl = "https://x-api.test/2" } };
        return (new XClient(new StubClients(handler), Options.Create(options), rotation, log), handler, rotation, log);
    }

    [Fact]
    public async Task A_post_refreshes_the_token_with_a_Basic_header_hands_the_new_refresh_token_on_and_posts_with_the_access_token_in_the_header_only()
    {
        var (client, h, rotation, _) = Make(_ => StubHandler.Reply(HttpStatusCode.Created, """{"data":{"id":"1900000000000000001","text":"x"}}"""));

        var result = await client.PostAsync(new XPost(Refresh, "نص\nhttps://news.test/a", null), default);

        Assert.Equal("1900000000000000001", result.Value);
        Assert.Equal("REFRESH-SECRET-2", rotation.Take()); // the caller saves it
        Assert.Null(rotation.Take());
        var token = h.Sent[0];
        Assert.StartsWith("Basic ", token.Authorization);
        Assert.DoesNotContain(Secret, token.Uri.ToString());
        Assert.Contains("refresh_token=" + Refresh, token.Body);
        var post = h.Sent[1];
        Assert.Equal("Bearer " + Access, post.Authorization);
        Assert.Equal("https://x-api.test/2/tweets", post.Uri.ToString());
        Assert.Contains("\"text\":", post.Body);
        Assert.DoesNotContain(Access, post.Uri.ToString());
    }

    [Fact]
    public async Task An_image_is_uploaded_first_and_attached_by_its_media_id()
    {
        var (client, h, _, _) = Make(r => r.Uri.AbsolutePath.EndsWith("/media/upload")
            ? StubHandler.Reply(HttpStatusCode.OK, """{"data":{"id":"m-1"}}""")
            : StubHandler.Reply(HttpStatusCode.Created, """{"data":{"id":"2"}}"""));
        Func<CancellationToken, Task<NetworkOutcome<VideoFile>>> image = _ => Task.FromResult(NetworkOutcome<VideoFile>.Success(new VideoFile(new MemoryStream([1, 2, 3]), 3, "image/png")));

        var result = await client.PostAsync(new XPost(Refresh, "t", image), default);

        Assert.True(result.Ok);
        Assert.Contains(h.Sent, r => r.Uri.AbsolutePath.EndsWith("/media/upload") && r.ContentType == "multipart/form-data");
        Assert.Contains("\"media_ids\":[\"m-1\"]", h.Sent.Last().Body);
    }

    [Theory]
    [InlineData(401, """{"title":"Unauthorized"}""", NetworkErrorKind.Token)]
    [InlineData(429, """{"title":"Too Many Requests"}""", NetworkErrorKind.RateLimited)]
    [InlineData(402, """{"title":"CreditsDepleted"}""", NetworkErrorKind.RateLimited)]
    [InlineData(503, """{}""", NetworkErrorKind.Unavailable)]
    [InlineData(403, """{"detail":"You are not allowed to create a Tweet with duplicate content."}""", NetworkErrorKind.Rejected)]
    public async Task Failures_are_told_apart(int status, string body, NetworkErrorKind kind)
    {
        var (client, _, _, _) = Make(_ => StubHandler.Reply((HttpStatusCode)status, body));

        var result = await client.PostAsync(new XPost(Refresh, "t", null), default);

        Assert.Equal(kind, result.Error!.Kind);
    }

    [Fact]
    public async Task A_refused_refresh_token_is_a_token_error_and_no_secret_reaches_a_message_or_a_log()
    {
        var handler = new StubHandler(_ => StubHandler.Reply(HttpStatusCode.BadRequest, $$"""{"error":"invalid_grant","error_description":"{{Refresh}} {{Secret}}"}"""));
        var log = new CapturingLogger<XClient>();
        var client = new XClient(new StubClients(handler), Options.Create(new SocialOptions { X = { ClientId = "c", ClientSecret = Secret, TokenUrl = "https://x-token.test/t" } }), new CredentialRotation(), log);

        var result = await client.GetMeAsync(Refresh, default);

        Assert.Equal(NetworkErrorKind.Token, result.Error!.Kind);
        Assert.DoesNotContain(Refresh, result.Error.Message + log.All);
        Assert.DoesNotContain(Secret, result.Error.Message + log.All);
        var down = await new XClient(new StubClients(new DownHandler()), Options.Create(new SocialOptions { X = { ClientId = "c", ClientSecret = Secret, TokenUrl = "https://x-token.test/t" } }), new CredentialRotation(), new CapturingLogger<XClient>()).GetMeAsync(Refresh, default);
        Assert.Equal(NetworkErrorKind.Unavailable, down.Error!.Kind);
    }

    [Fact]
    public async Task Public_metrics_become_the_four_counts_with_reposts_and_quotes_as_shares_and_ids_are_checked()
    {
        var (client, h, _, _) = Make(_ => StubHandler.Reply(HttpStatusCode.OK, """{"data":{"id":"1","public_metrics":{"impression_count":900,"like_count":30,"retweet_count":5,"quote_count":2,"reply_count":4}}}"""));

        var stats = (await client.GetStatsAsync(Refresh, "1900000000000000001", default)).Value!;

        Assert.Equal((900, 30, 7, 4), (stats.Views, stats.Likes, stats.Shares, stats.Comments));
        Assert.EndsWith("/tweets/1900000000000000001?tweet.fields=public_metrics", h.Sent.Last().Uri.ToString());
        Assert.Equal(NetworkErrorKind.Rejected, (await client.GetStatsAsync(Refresh, "../me", default)).Error!.Kind);
        Assert.Equal(NetworkErrorKind.Rejected, (await client.DeleteAsync(Refresh, "1/2", default)).Error!.Kind);
    }

    [Fact]
    public async Task The_sign_in_asks_for_offline_access_with_an_S256_challenge_and_the_exchange_needs_a_refresh_token()
    {
        var handler = StubHandler.Json(HttpStatusCode.OK, """{"access_token":"A"}""");
        var oauth = new XOAuth(new StubClients(handler), Options.Create(new SocialOptions { X = { ClientId = "x-client", ClientSecret = Secret, RedirectUri = "https://app.test/social/oauth/x", TokenUrl = "https://x-token.test/t" } }),
            new CapturingLogger<XOAuth>());

        var url = oauth.BuildAuthorizeUrl("st", "ch");
        Assert.Contains("offline.access", url);
        Assert.Contains("code_challenge_method=S256", url);
        Assert.DoesNotContain(Secret, url);
        var result = await oauth.ExchangeCodeAsync("c", "v", default);
        Assert.Equal(NetworkErrorKind.Rejected, result.Error!.Kind); // no refresh_token in the answer
        Assert.StartsWith("Basic ", handler.Sent.Single().Authorization);
    }
}

public class InstagramClientTests
{
    private const string Token = "PAGE-TOKEN-SECRET";

    private static (InstagramClient Client, StubHandler Handler, CapturingLogger<InstagramClient> Log) Make(Func<SentRequest, HttpResponseMessage> answer, int attempts = 3)
    {
        var handler = new StubHandler(answer);
        var log = new CapturingLogger<InstagramClient>();
        var options = new SocialOptions { Facebook = { GraphBaseUrl = "https://graph.test", ApiVersion = "v99.0", AppSecret = "fake-app-secret" }, Instagram = { StatusPollSeconds = 0, StatusPollAttempts = attempts } };
        return (new InstagramClient(new StubClients(handler), Options.Create(options), log), handler, log);
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) => StubHandler.Reply(status, json);

    [Fact]
    public async Task Publishing_is_two_steps_with_a_wait_for_the_container_between_them_and_the_token_in_the_header_only()
    {
        var polls = 0;
        var (client, h, _) = Make(r =>
        {
            var path = r.Uri.AbsolutePath;
            if (path.EndsWith("/1784/media")) return Json("""{"id":"c-1"}""");
            if (path.EndsWith("/c-1")) return Json(++polls < 2 ? """{"status_code":"IN_PROGRESS"}""" : """{"status_code":"FINISHED"}""");
            if (path.EndsWith("/1784/media_publish")) return Json("""{"id":"m-9"}""");
            return Json("""{"permalink":"https://www.instagram.com/p/XYZ/"}""");
        });

        var result = await client.PublishImageAsync(Token, "1784", "https://news.test/i.jpg", "عنوان\n\nhttps://news.test/a", default);

        Assert.Equal(("m-9", "https://www.instagram.com/p/XYZ/"), (result.Value!.ExternalId, result.Value.Url));
        Assert.Equal(2, polls);
        var created = h.Sent[0];
        Assert.Equal("Bearer " + Token, created.Authorization);
        Assert.Contains("image_url=https%3A%2F%2Fnews.test%2Fi.jpg", created.Body);
        Assert.DoesNotContain(Token, string.Join("|", h.Sent.Select(s => s.Uri)));
        Assert.True(h.Sent.FindIndex(s => s.Uri.AbsolutePath.EndsWith("media_publish")) > h.Sent.FindIndex(s => s.Uri.AbsolutePath.EndsWith("/c-1")));
    }

    [Theory]
    [InlineData("ERROR")]
    [InlineData("EXPIRED")]
    public async Task A_container_Meta_could_not_process_is_a_rejection_and_nothing_is_published(string status)
    {
        var (client, h, _) = Make(r => r.Uri.AbsolutePath.EndsWith("/media") ? Json("""{"id":"c-1"}""") : Json($$"""{"status_code":"{{status}}"}"""));

        var result = await client.PublishImageAsync(Token, "1784", "https://news.test/i.jpg", "x", default);

        Assert.Equal(NetworkErrorKind.Rejected, result.Error!.Kind);
        Assert.DoesNotContain(h.Sent, s => s.Uri.AbsolutePath.EndsWith("media_publish"));
    }

    [Fact]
    public async Task A_container_still_in_progress_after_the_last_look_is_a_wait_not_a_refusal()
    {
        var (client, _, _) = Make(r => r.Uri.AbsolutePath.EndsWith("/media") ? Json("""{"id":"c-1"}""") : Json("""{"status_code":"IN_PROGRESS"}"""), attempts: 2);

        Assert.Equal(NetworkErrorKind.Unavailable, (await client.PublishImageAsync(Token, "1784", "https://news.test/i.jpg", "x", default)).Error!.Kind);
    }

    [Fact]
    public async Task A_failed_permalink_does_not_fail_a_post_that_is_out_and_a_Graph_error_is_classified_without_the_token()
    {
        var (client, _, _) = Make(r => r.Uri.AbsolutePath switch
        {
            var p when p.EndsWith("/1784/media") => Json("""{"id":"c-1"}"""),
            var p when p.EndsWith("/c-1") => Json("""{"status_code":"FINISHED"}"""),
            var p when p.EndsWith("media_publish") => Json("""{"id":"m-9"}"""),
            _ => Json("""{"error":{"message":"boom","code":2}}""", HttpStatusCode.InternalServerError)
        });
        var result = await client.PublishImageAsync(Token, "1784", "https://news.test/i.jpg", "x", default);
        Assert.Equal("m-9", result.Value!.ExternalId);

        var (denied, _, log) = Make(_ => Json("{\"error\":{\"message\":\"bad " + Token + "\",\"code\":190}}", HttpStatusCode.BadRequest));
        var failed = await denied.PublishImageAsync(Token, "1784", "https://news.test/i.jpg", "x", default);
        Assert.Equal(NetworkErrorKind.Token, failed.Error!.Kind);
        Assert.DoesNotContain(Token, failed.Error.Message + log.All);
    }

    [Fact]
    public async Task Stats_leave_views_and_shares_unknown_and_comments_keep_the_handle_only()
    {
        var (client, h, _) = Make(r => r.Uri.AbsolutePath.EndsWith("/comments")
            ? Json("""{"data":[{"id":"c1","text":"رائع","timestamp":"2026-12-21T08:00:00+0000","username":"sara_s","from":{"id":"999"}},{"id":"c2","text":" "}],"paging":{"cursors":{"after":"A1"},"next":"https://graph.test/n"}}""")
            : Json("""{"like_count":12,"comments_count":3,"id":"m-9"}"""));

        var stats = (await client.GetStatsAsync(Token, "m-9", default)).Value!;
        var batch = (await client.ListCommentsAsync(Token, "m-9", "PREV", 25, default)).Value!;

        Assert.Equal((null, 12, null, 3), (stats.Views, stats.Likes, stats.Shares, stats.Comments));
        var one = Assert.Single(batch.Comments);
        Assert.Equal(("c1", "sara_s", "رائع"), (one.ExternalId, one.AuthorName, one.Text));
        Assert.Equal("A1", batch.NextCursor);
        Assert.Contains("after=PREV", h.Sent.Last().Uri.ToString());
        Assert.DoesNotContain("999", System.Text.Json.JsonSerializer.Serialize(batch));
    }

    [Fact]
    public async Task The_sign_in_lists_only_Pages_with_a_linked_Instagram_account_with_the_token_in_the_header()
    {
        var handler = StubHandler.Json(HttpStatusCode.OK, """
            {"data":[{"id":"555","name":"صفحة","access_token":"PT1","instagram_business_account":{"id":"1784","username":"newsroom_ig"}},
                     {"id":"556","name":"no instagram","access_token":"PT2"}]}
            """);
        var options = Options.Create(new SocialOptions { Facebook = { AppId = "1", AppSecret = "fake-app-secret", RedirectUri = "https://app.test/fb", GraphBaseUrl = "https://graph.test", ApiVersion = "v99.0" }, Instagram = { RedirectUri = "https://app.test/ig" } });
        var facebook = new FacebookOAuth(new StubClients(handler), options, new CapturingLogger<FacebookOAuth>());
        var oauth = new InstagramOAuth(facebook, new StubClients(handler), options, new CapturingLogger<InstagramOAuth>());

        var accounts = (await oauth.ListAccountsAsync("USER-TOKEN", default)).Value!;

        var found = Assert.Single(accounts);
        Assert.Equal(("1784", "newsroom_ig", "PT1"), (found.Id, found.Username, found.PageAccessToken));
        Assert.Equal("Bearer USER-TOKEN", handler.Sent.Single().Authorization);
        var url = oauth.BuildAuthorizeUrl("st", "ch");
        Assert.Contains("instagram_content_publish", url);
        Assert.Contains(Uri.EscapeDataString("https://app.test/ig"), url);
        Assert.DoesNotContain("fake-app-secret", url);
    }

    [Theory]
    [InlineData("https://news.test/i.jpg", true)]
    [InlineData("http://news.test/i.jpg", false)]
    [InlineData("https://evil.example/i.jpg", false)]
    [InlineData("https://user:pw@news.test/i.jpg", false)]
    [InlineData("/i.jpg", false)]
    public void The_image_must_be_a_public_https_address_on_an_allowed_host(string address, bool allowed)
    {
        var net = new InstagramNetwork(new NoInstagram(), Options.Create(new SocialOptions { SiteBaseUrl = "https://news.test" }));
        Assert.Equal(allowed, net.ImageAllowed(address));
    }

    private sealed class NoInstagram : IInstagramClient
    {
        public Task<NetworkOutcome<ConnectedTarget>> GetAccountAsync(string token, string igUserId, CancellationToken ct) => throw new NotSupportedException();
        public Task<NetworkOutcome<PublishedItem>> PublishImageAsync(string token, string igUserId, string imageUrl, string caption, CancellationToken ct) => throw new NotSupportedException();
        public Task<NetworkOutcome<PostStats>> GetStatsAsync(string token, string mediaId, CancellationToken ct) => throw new NotSupportedException();
        public Task<NetworkOutcome<CommentBatch>> ListCommentsAsync(string token, string mediaId, string? cursor, int max, CancellationToken ct) => throw new NotSupportedException();
    }
}
