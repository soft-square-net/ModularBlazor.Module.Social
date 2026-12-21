using System.Net;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Stats;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;
using soft.square.net.WebApi.Modules.Social.UnitTests.Support;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Networks;

public class TextCleanTests
{
    [Fact]
    public void Arabic_marks_and_emoji_stay_and_the_override_controls_and_control_characters_go()
    {
        Assert.Equal("مرحبا 😀 \u200Fبكم", TextClean.Clip("  مرحبا 😀 \u200F\u202Eبكم\u202C\u0007 ", 100));
        Assert.Equal("a\u2066b", "a" + TextClean.Clip("\u2066\u2067\u2068\u2069", 10) + "\u2066b"); // nothing is left of only controls: null
        Assert.Null(TextClean.Clip("\u202E\u202C", 10));
        Assert.Null(TextClean.Clip("   ", 10));
        Assert.Null(TextClean.Clip(null, 10));
    }

    [Fact]
    public void A_cut_never_splits_a_surrogate_pair()
    {
        var cut = TextClean.Clip("ab😀cd", 3)!; // 'a', 'b', and half of the emoji
        Assert.Equal("ab", cut);
    }
}

public class SocialMetricAndCommentTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_metric_keeps_unknown_counts_as_null_and_a_failure_keeps_the_numbers()
    {
        var m = SocialMetric.Start(Guid.NewGuid(), "youtube", Now);
        Assert.True(m.TryClaim("a", Now, Now.AddMinutes(5)));
        m.Fetched(10, null, null, 2, Now, Now.AddMinutes(15));
        Assert.Equal((10, null, null, 2), (m.Views, m.Likes, m.Shares, m.Comments));
        Assert.Null(m.LeaseOwner);

        m.Failed(new string('x', 900), Now.AddMinutes(30));
        Assert.Equal(1, m.FailedAttempts);
        Assert.Equal(SocialMetric.ErrorLength, m.LastError!.Length);
        Assert.Equal(10, m.Views);
    }

    [Fact]
    public void A_comment_needs_its_id_and_clips_what_the_network_sent()
    {
        Assert.Throws<DomainException>(() => SocialComment.Read(Guid.NewGuid(), "youtube", " ", null, "x", "t", Now, Now));
        var c = SocialComment.Read(Guid.NewGuid(), "youtube", "c1", "", new string('س', 500), new string('ع', 5000), Now, Now);
        Assert.Equal(SocialComment.AuthorLength, c.AuthorName!.Length);
        Assert.Equal(SocialComment.TextLength, c.Text.Length);
        Assert.Null(c.ParentExternalId);
    }
}

public class StatsReadBackClientTests
{
    private const string Refresh = "REFRESH-SECRET-1";
    private const string Access = "ACCESS-SECRET-1";
    private const string Token = """{"access_token":"ACCESS-SECRET-1","expires_in":3599}""";

    private static (YouTubeClient Client, YtHandler Handler, CapturingLogger<YouTubeClient> Log) MakeYt(Func<YtRequest, HttpResponseMessage> answer)
    {
        var handler = new YtHandler(r => r.Url.StartsWith("https://oauth.test/token") ? YtHandler.Json(HttpStatusCode.OK, Token) : answer(r));
        var log = new CapturingLogger<YouTubeClient>();
        var options = new SocialOptions { YouTube = { ClientId = "c", ClientSecret = "fake-client-secret", TokenUrl = "https://oauth.test/token", ApiBaseUrl = "https://yt.test/youtube/v3" } };
        return (new YouTubeClient(new StubClients(handler), Options.Create(options), log), handler, log);
    }

    [Fact]
    public async Task YouTube_counts_come_as_strings_a_hidden_count_is_null_and_there_is_no_share_count()
    {
        var (client, h, _) = MakeYt(_ => YtHandler.Json(HttpStatusCode.OK, """{"items":[{"id":"dQw4w9WgXcQ","statistics":{"viewCount":"1200","likeCount":"80","commentCount":"6"}}]}"""));

        var stats = await client.GetStatsAsync(Refresh, "dQw4w9WgXcQ", default);

        Assert.Equal((1200, 80, null, 6), (stats.Value!.Views, stats.Value.Likes, stats.Value.Shares, stats.Value.Comments));
        var call = h.Sent.Last();
        Assert.Equal("Bearer " + Access, call.Authorization);
        Assert.Equal("https://yt.test/youtube/v3/videos?part=statistics&id=dQw4w9WgXcQ", call.Url);
        Assert.DoesNotContain(Refresh, call.Url);
    }

    [Fact]
    public async Task A_missing_video_a_bad_id_and_a_used_up_quota_are_told_apart_without_a_secret_in_the_log()
    {
        var (gone, _, _) = MakeYt(_ => YtHandler.Json(HttpStatusCode.OK, """{"items":[]}"""));
        Assert.Equal(NetworkErrorKind.Rejected, (await gone.GetStatsAsync(Refresh, "dQw4w9WgXcQ", default)).Error!.Kind);
        Assert.Equal(NetworkErrorKind.Rejected, (await gone.GetStatsAsync(Refresh, "<bad>", default)).Error!.Kind);

        var (quota, h, log) = MakeYt(_ => YtHandler.Json(HttpStatusCode.Forbidden, """{"error":{"code":403,"message":"ACCESS-SECRET-1 quota","errors":[{"reason":"quotaExceeded"}]}}"""));
        var failed = await quota.GetStatsAsync(Refresh, "dQw4w9WgXcQ", default);
        Assert.Equal(NetworkErrorKind.RateLimited, failed.Error!.Kind);
        Assert.True(failed.Error.RetryAfter >= TimeSpan.FromHours(1));
        Assert.DoesNotContain(Access, log.All);
        Assert.DoesNotContain(Refresh, log.All);
        Assert.DoesNotContain(Access, failed.Error.Message);
        Assert.NotEmpty(h.Sent);
    }

    [Fact]
    public async Task YouTube_comments_keep_the_display_name_only_and_give_the_next_page()
    {
        var (client, h, _) = MakeYt(_ => YtHandler.Json(HttpStatusCode.OK, """
            {"nextPageToken":"NEXT","items":[
              {"id":"t1","snippet":{"topLevelComment":{"id":"c1","snippet":{"textDisplay":"تعليق رائع","authorDisplayName":"سارة","authorChannelId":{"value":"UCsecretperson"},"authorProfileImageUrl":"https://x/p.png","publishedAt":"2026-12-21T08:00:00Z"}}}},
              {"id":"t2","snippet":{"topLevelComment":{"id":"c2","snippet":{"authorDisplayName":"no text"}}}}]}
            """));

        var batch = (await client.ListCommentsAsync(Refresh, "dQw4w9WgXcQ", "PAGE1", 50, default)).Value!;

        var one = Assert.Single(batch.Comments);
        Assert.Equal(("c1", "سارة", "تعليق رائع"), (one.ExternalId, one.AuthorName, one.Text));
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero), one.PostedAt);
        Assert.Equal("NEXT", batch.NextCursor);
        Assert.Contains("pageToken=PAGE1", h.Sent.Last().Url);
        Assert.Contains("maxResults=50", h.Sent.Last().Url);
        Assert.DoesNotContain("UCsecretperson", System.Text.Json.JsonSerializer.Serialize(batch)); // nothing about the person but the name
    }

    private static (FacebookNetwork Net, StubHandler Handler) MakeFb(StubHandler h) =>
        (new FacebookNetwork(new StubClients(h), Options.Create(new SocialOptions { Facebook = { GraphBaseUrl = "https://graph.test", ApiVersion = "v99.0", AppSecret = "fake-app-secret" } }),
            new CapturingLogger<FacebookNetwork>()), h);

    [Fact]
    public async Task Facebook_counts_come_from_one_call_with_the_token_in_the_header_and_views_stay_unknown()
    {
        var (net, h) = MakeFb(StubHandler.Json(HttpStatusCode.OK, """{"id":"555_1","shares":{"count":4},"reactions":{"summary":{"total_count":31}},"comments":{"summary":{"total_count":7}}}"""));

        var stats = await net.ReadStatsAsync(new StatsRequest("EAAFAKE", "555", "555_1"), default);

        Assert.Equal((null, 31, 4, 7), (stats.Value!.Views, stats.Value.Likes, stats.Value.Shares, stats.Value.Comments));
        var sent = Assert.Single(h.Sent);
        Assert.Equal("Bearer EAAFAKE", sent.Authorization);
        Assert.DoesNotContain("EAAFAKE", sent.Uri.ToString());
        Assert.True(net.SupportsStats && net.SupportsComments);
    }

    [Fact]
    public async Task Facebook_comments_read_the_name_when_the_network_gives_it_and_page_by_cursor()
    {
        var (net, h) = MakeFb(StubHandler.Json(HttpStatusCode.OK, """
            {"data":[{"id":"c1","message":"شكرا","created_time":"2026-12-21T08:00:00+0000","from":{"name":"علي","id":"999"}},
                     {"id":"c2","message":"anon","created_time":"2026-12-21T07:00:00+0000","parent":{"id":"c1"}}],
             "paging":{"cursors":{"after":"AFTER1"},"next":"https://graph.test/next"}}
            """));

        var batch = (await net.ReadCommentsAsync(new CommentsRequest("EAAFAKE", "555", "555_1", "PREV", 25), default)).Value!;

        Assert.Equal(["علي", null], batch.Comments.Select(c => c.AuthorName));
        Assert.Equal("c1", batch.Comments[1].ParentExternalId);
        Assert.Equal("AFTER1", batch.NextCursor);
        Assert.Contains("after=PREV", h.Sent.Single().Uri.ToString());
        Assert.DoesNotContain("999", System.Text.Json.JsonSerializer.Serialize(batch)); // the commenter's id is not kept
    }

    [Fact]
    public void Telegram_gives_no_read_back_and_a_network_that_does_not_say_so_gives_a_clear_refusal()
    {
        var telegram = new TelegramNetwork(new StubClients(StubHandler.Json(HttpStatusCode.OK, "{}")), Options.Create(new SocialOptions()), new CapturingLogger<TelegramNetwork>());
        var asInterface = (ISocialNetwork)telegram;
        Assert.False(asInterface.SupportsStats);
        Assert.False(asInterface.SupportsComments);
        Assert.Equal(NetworkErrorKind.Rejected, asInterface.ReadStatsAsync(new StatsRequest("t", "c", "1"), default).Result.Error!.Kind);
        Assert.Equal(NetworkErrorKind.Rejected, asInterface.ReadCommentsAsync(new CommentsRequest("t", "c", "1", null, 10), default).Result.Error!.Kind);
    }
}
