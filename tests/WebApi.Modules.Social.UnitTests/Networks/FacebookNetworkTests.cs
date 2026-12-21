using System.Net;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;
using soft.square.net.WebApi.Modules.Social.UnitTests.Support;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Networks;

/// <summary>The Facebook Page provider against a hand-written handler: made-up tokens, a made-up Graph host.</summary>
public class FacebookNetworkTests
{
    private const string Token = "EAAFAKEPAGETOKEN";
    private const string AppSecret = "fake-app-secret";

    private static (FacebookNetwork Network, StubHandler Handler, CapturingLogger<FacebookNetwork> Log) Make(StubHandler handler, string mode = "link")
    {
        var log = new CapturingLogger<FacebookNetwork>();
        var options = new SocialOptions { Facebook = { GraphBaseUrl = "https://graph.test", ApiVersion = "v99.0", AppSecret = AppSecret, PostMode = mode } };
        return (new FacebookNetwork(new StubClients(handler), Options.Create(options), log), handler, log);
    }

    private static PublishRequest Post(string? image = null) => new(Token, "555", "عنوان الخبر", "https://news.test/a/1", image, "ar");

    [Fact]
    public async Task Connect_reads_the_page_with_the_token_in_the_header_only()
    {
        var (net, h, _) = Make(StubHandler.Json(HttpStatusCode.OK, """{"id":"555","name":"صفحة"}"""));

        var result = await net.ConnectAsync(new ConnectRequest(Token, "555"), default);

        Assert.True(result.Ok);
        Assert.Equal("555", result.Value!.ExternalId);
        var sent = Assert.Single(h.Sent);
        Assert.Equal("Bearer " + Token, sent.Authorization);
        Assert.StartsWith("https://graph.test/v99.0/555", sent.Uri.ToString());
        Assert.DoesNotContain(Token, sent.Uri.ToString());
    }

    [Fact]
    public async Task Link_mode_posts_a_feed_item_with_the_message_and_the_link()
    {
        var (net, h, _) = Make(StubHandler.Json(HttpStatusCode.OK, """{"id":"555_999"}"""));

        var result = await net.PublishAsync(Post(image: "https://news.test/i.jpg"), default);

        Assert.True(result.Ok);
        Assert.Equal("555_999", result.Value!.ExternalId);
        var sent = Assert.Single(h.Sent);
        Assert.EndsWith("/555/feed", sent.Uri.AbsolutePath);
        Assert.Equal("Bearer " + Token, sent.Authorization);
        Assert.Contains("link=" + Uri.EscapeDataString("https://news.test/a/1"), sent.Body);
        Assert.DoesNotContain("i.jpg", sent.Body);
        Assert.DoesNotContain(Token, sent.Body);
    }

    [Fact]
    public async Task Photo_mode_posts_the_image_with_text_and_link_in_the_caption()
    {
        var (net, h, _) = Make(StubHandler.Json(HttpStatusCode.OK, """{"id":"1","post_id":"555_1000"}"""), mode: "photo");

        var result = await net.PublishAsync(Post(image: "https://news.test/i.jpg"), default);

        Assert.Equal("555_1000", result.Value!.ExternalId);
        var sent = Assert.Single(h.Sent);
        Assert.EndsWith("/555/photos", sent.Uri.AbsolutePath);
        Assert.Contains("url=" + Uri.EscapeDataString("https://news.test/i.jpg"), sent.Body);
        Assert.Contains(Uri.EscapeDataString("https://news.test/a/1"), sent.Body);
    }

    [Fact]
    public async Task Photo_mode_without_an_image_posts_a_link()
    {
        var (net, h, _) = Make(StubHandler.Json(HttpStatusCode.OK, """{"id":"555_1"}"""), mode: "photo");
        await net.PublishAsync(Post(image: null), default);
        Assert.EndsWith("/555/feed", Assert.Single(h.Sent).Uri.AbsolutePath);
    }

    [Theory]
    [InlineData(190, NetworkErrorKind.Token)]
    [InlineData(200, NetworkErrorKind.Token)]
    [InlineData(4, NetworkErrorKind.RateLimited)]
    [InlineData(32, NetworkErrorKind.RateLimited)]
    [InlineData(100, NetworkErrorKind.Rejected)]
    [InlineData(2, NetworkErrorKind.Unavailable)]
    public async Task Graph_error_codes_map_to_error_kinds(int code, NetworkErrorKind kind)
    {
        var (net, _, _) = Make(StubHandler.Json(HttpStatusCode.BadRequest, $$$"""{"error":{"message":"m","type":"OAuthException","code":{{{code}}}}}"""));
        Assert.Equal(kind, (await net.PublishAsync(Post(), default)).Error!.Kind);
    }

    [Fact]
    public async Task A_rejection_that_echoes_the_token_or_secret_is_cleaned_in_the_message_and_the_log()
    {
        var (net, _, log) = Make(StubHandler.Json(HttpStatusCode.BadRequest, $$$"""{"error":{"message":"bad {{{Token}}} and {{{AppSecret}}}","code":100}}"""));

        var result = await net.PublishAsync(Post(), default);

        Assert.Equal(NetworkErrorKind.Rejected, result.Error!.Kind);
        Assert.DoesNotContain(Token, result.Error.Message);
        Assert.DoesNotContain(AppSecret, result.Error.Message);
        Assert.DoesNotContain(Token, log.All);
        Assert.DoesNotContain(AppSecret, log.All);
    }

    [Fact]
    public async Task A_dropped_connection_is_unavailable_and_leaks_nothing()
    {
        var log = new CapturingLogger<FacebookNetwork>();
        var net = new FacebookNetwork(new StubClients(new DownHandler()), Options.Create(new SocialOptions()), log);
        var result = await net.PublishAsync(Post(), default);
        Assert.Equal(NetworkErrorKind.Unavailable, result.Error!.Kind);
        Assert.DoesNotContain(Token, result.Error.Message + log.All);
    }

    [Fact]
    public async Task Delete_sends_DELETE_and_needs_success_true()
    {
        var (net, h, _) = Make(StubHandler.Json(HttpStatusCode.OK, """{"success":true}"""));
        Assert.True((await net.DeleteAsync(new DeleteRequest(Token, "555", "555_999"), default)).Ok);
        Assert.Equal(HttpMethod.Delete, Assert.Single(h.Sent).Method);

        var (net2, _, _) = Make(StubHandler.Json(HttpStatusCode.OK, """{"success":false}"""));
        Assert.False((await net2.DeleteAsync(new DeleteRequest(Token, "555", "555_999"), default)).Ok);
    }

    [Fact]
    public void Measure_counts_code_points_only_of_the_text()
    {
        var (net, _, _) = Make(StubHandler.Json(HttpStatusCode.OK, "{}"));
        Assert.Equal(2, net.Measure("😀x", "https://x.test"));
    }
}
