using System.Net;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;
using soft.square.net.WebApi.Modules.Social.UnitTests.Support;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Networks;

/// <summary>The Telegram provider against a hand-written HTTP handler: no socket, no real bot, a made-up token.</summary>
public class TelegramNetworkTests
{
    private const string Token = "123456:FAKE-TOKEN-for-tests";
    private static readonly string Ok = """{"ok":true,"result":{"message_id":77,"chat":{"username":"newsroom"}}}""";

    private static (TelegramNetwork Network, StubHandler Handler, CapturingLogger<TelegramNetwork> Log) Make(StubHandler handler)
    {
        var log = new CapturingLogger<TelegramNetwork>();
        return (new TelegramNetwork(new StubClients(handler), Options.Create(new SocialOptions { Telegram = { ApiBaseUrl = "https://telegram.test" } }), log), handler, log);
    }

    private static PublishRequest Post(string text = "عنوان الخبر", string? image = null) =>
        new(Token, "@newsroom", text, "https://news.test/a/1", image, "ar");

    [Fact]
    public async Task Connect_succeeds_for_an_administrator_bot()
    {
        var (net, h, _) = Make(StubHandler.Sequence(
            (HttpStatusCode.OK, """{"ok":true,"result":{"id":123456}}"""),
            (HttpStatusCode.OK, """{"ok":true,"result":{"id":-1001,"type":"channel","title":"غرفة الأخبار"}}"""),
            (HttpStatusCode.OK, """{"ok":true,"result":{"status":"administrator","can_post_messages":true}}""")));

        var result = await net.ConnectAsync(new ConnectRequest(Token, "@newsroom"), default);

        Assert.True(result.Ok);
        Assert.Equal("-1001", result.Value!.ExternalId);
        Assert.Equal("غرفة الأخبار", result.Value.DisplayName);
        Assert.Equal(3, h.Sent.Count);
        Assert.All(h.Sent, s => Assert.StartsWith("https://telegram.test/bot" + Token + "/", s.Uri.ToString()));
    }

    [Fact]
    public async Task Connect_refuses_a_bot_that_may_not_post()
    {
        var (net, _, _) = Make(StubHandler.Sequence(
            (HttpStatusCode.OK, """{"ok":true,"result":{"id":123456}}"""),
            (HttpStatusCode.OK, """{"ok":true,"result":{"id":-1001,"type":"channel","title":"x"}}"""),
            (HttpStatusCode.OK, """{"ok":true,"result":{"status":"administrator","can_post_messages":false}}""")));

        var result = await net.ConnectAsync(new ConnectRequest(Token, "@newsroom"), default);

        Assert.False(result.Ok);
        Assert.Equal(NetworkErrorKind.Token, result.Error!.Kind);
    }

    [Fact]
    public async Task Connect_refuses_a_plain_member_and_a_private_chat()
    {
        var (net, _, _) = Make(StubHandler.Sequence(
            (HttpStatusCode.OK, """{"ok":true,"result":{"id":123456}}"""),
            (HttpStatusCode.OK, """{"ok":true,"result":{"id":5,"type":"private","title":"x"}}""")));
        var notChannel = await net.ConnectAsync(new ConnectRequest(Token, "@someone"), default);
        Assert.Equal(NetworkErrorKind.Rejected, notChannel.Error!.Kind);

        var (net2, _, _) = Make(StubHandler.Sequence(
            (HttpStatusCode.OK, """{"ok":true,"result":{"id":123456}}"""),
            (HttpStatusCode.OK, """{"ok":true,"result":{"id":-1001,"type":"channel","title":"x"}}"""),
            (HttpStatusCode.OK, """{"ok":true,"result":{"status":"member"}}""")));
        var member = await net2.ConnectAsync(new ConnectRequest(Token, "@newsroom"), default);
        Assert.Equal(NetworkErrorKind.Token, member.Error!.Kind);
    }

    [Fact]
    public async Task Connect_with_an_unknown_token_is_a_token_error_without_the_token()
    {
        var (net, _, _) = Make(StubHandler.Json(HttpStatusCode.Unauthorized, $$"""{"ok":false,"error_code":401,"description":"Unauthorized {{Token}}"}"""));

        var result = await net.ConnectAsync(new ConnectRequest(Token, "@newsroom"), default);

        Assert.Equal(NetworkErrorKind.Token, result.Error!.Kind);
        Assert.DoesNotContain(Token, result.Error.Message);
    }

    [Fact]
    public async Task Connect_with_an_unknown_channel_says_so()
    {
        var (net, _, _) = Make(StubHandler.Sequence(
            (HttpStatusCode.OK, """{"ok":true,"result":{"id":123456}}"""),
            (HttpStatusCode.BadRequest, """{"ok":false,"error_code":400,"description":"Bad Request: chat not found"}""")));

        var result = await net.ConnectAsync(new ConnectRequest(Token, "@nobody"), default);

        Assert.Equal(NetworkErrorKind.Rejected, result.Error!.Kind);
        Assert.Contains("channel", result.Error.Message);
    }

    [Fact]
    public async Task Publish_text_sends_escaped_html_with_the_link_on_its_own_line()
    {
        var (net, h, _) = Make(StubHandler.Json(HttpStatusCode.OK, Ok));

        var result = await net.PublishAsync(Post("<b>R&D</b> خبر"), default);

        Assert.True(result.Ok);
        Assert.Equal("77", result.Value!.ExternalId);
        Assert.Equal("https://t.me/newsroom/77", result.Value.Url);
        var sent = Assert.Single(h.Sent);
        Assert.EndsWith("/sendMessage", sent.Uri.AbsolutePath);
        using var body = System.Text.Json.JsonDocument.Parse(sent.Body);
        Assert.Equal("HTML", body.RootElement.GetProperty("parse_mode").GetString());
        var text = body.RootElement.GetProperty("text").GetString()!;
        Assert.StartsWith("&lt;b&gt;R&amp;D&lt;/b&gt; خبر\n\n<a href=\"https://news.test/a/1\">", text);
    }

    [Fact]
    public async Task Publish_with_an_image_sends_a_photo_with_the_caption()
    {
        var (net, h, _) = Make(StubHandler.Json(HttpStatusCode.OK, Ok));

        var result = await net.PublishAsync(Post(image: "https://news.test/i.jpg"), default);

        Assert.True(result.Ok);
        var sent = Assert.Single(h.Sent);
        Assert.EndsWith("/sendPhoto", sent.Uri.AbsolutePath);
        Assert.Contains("https://news.test/i.jpg", sent.Body);
    }

    [Fact]
    public async Task Publish_falls_back_to_a_message_when_telegram_cannot_use_the_photo()
    {
        var (net, h, _) = Make(StubHandler.Sequence(
            (HttpStatusCode.BadRequest, """{"ok":false,"error_code":400,"description":"Bad Request: wrong type of the web page content"}"""),
            (HttpStatusCode.OK, Ok)));

        var result = await net.PublishAsync(Post(image: "https://news.test/i.jpg"), default);

        Assert.True(result.Ok);
        Assert.EndsWith("/sendPhoto", h.Sent[0].Uri.AbsolutePath);
        Assert.EndsWith("/sendMessage", h.Sent[1].Uri.AbsolutePath);
    }

    [Fact]
    public async Task Publish_rate_limit_carries_retry_after()
    {
        var (net, _, _) = Make(StubHandler.Json((HttpStatusCode)429, """{"ok":false,"error_code":429,"description":"Too Many Requests: retry after 12","parameters":{"retry_after":12}}"""));

        var result = await net.PublishAsync(Post(), default);

        Assert.Equal(NetworkErrorKind.RateLimited, result.Error!.Kind);
        Assert.Equal(TimeSpan.FromSeconds(12), result.Error.RetryAfter);
    }

    [Fact]
    public async Task Publish_forbidden_is_a_token_error()
    {
        var (net, _, _) = Make(StubHandler.Json(HttpStatusCode.Forbidden, """{"ok":false,"error_code":403,"description":"Forbidden: bot was kicked from the channel chat"}"""));
        Assert.Equal(NetworkErrorKind.Token, (await net.PublishAsync(Post(), default)).Error!.Kind);
    }

    [Fact]
    public async Task Publish_server_error_is_unavailable()
    {
        var (net, _, _) = Make(StubHandler.Json(HttpStatusCode.BadGateway, "<html>bad gateway</html>"));
        Assert.Equal(NetworkErrorKind.Unavailable, (await net.PublishAsync(Post(), default)).Error!.Kind);
    }

    [Fact]
    public async Task A_dropped_connection_is_unavailable_and_neither_message_nor_log_holds_the_token()
    {
        var log = new CapturingLogger<TelegramNetwork>();
        var net = new TelegramNetwork(new StubClients(new DownHandler()), Options.Create(new SocialOptions { Telegram = { ApiBaseUrl = "https://telegram.test" } }), log);

        var result = await net.PublishAsync(Post(), default);

        Assert.Equal(NetworkErrorKind.Unavailable, result.Error!.Kind);
        Assert.DoesNotContain(Token, result.Error.Message);
        Assert.DoesNotContain(Token, log.All);
    }

    [Fact]
    public async Task Logs_hold_no_token_after_an_error_answer_that_echoes_it()
    {
        var (net, _, log) = Make(StubHandler.Json(HttpStatusCode.BadRequest, $$"""{"ok":false,"error_code":400,"description":"bad {{Token}}"}"""));

        var result = await net.PublishAsync(Post(), default);

        Assert.DoesNotContain(Token, result.Error!.Message);
        Assert.DoesNotContain(Token, log.All);
    }

    [Fact]
    public async Task Delete_calls_deleteMessage_and_rejects_a_bad_id_without_a_call()
    {
        var (net, h, _) = Make(StubHandler.Json(HttpStatusCode.OK, """{"ok":true,"result":true}"""));

        Assert.True((await net.DeleteAsync(new DeleteRequest(Token, "@newsroom", "77"), default)).Ok);
        Assert.EndsWith("/deleteMessage", Assert.Single(h.Sent).Uri.AbsolutePath);

        var bad = await net.DeleteAsync(new DeleteRequest(Token, "@newsroom", "abc"), default);
        Assert.Equal(NetworkErrorKind.Rejected, bad.Error!.Kind);
        Assert.Single(h.Sent);
    }

    [Fact]
    public void Measure_counts_code_points_and_the_link()
    {
        var (net, _, _) = Make(StubHandler.Json(HttpStatusCode.OK, Ok));
        // "😀" is two UTF-16 units but one character.
        Assert.Equal(1 + 2 + "https://x.test/a".Length, net.Measure("😀", "https://x.test/a"));
        Assert.Equal(1024, net.Limit(true));
        Assert.Equal(4096, net.Limit(false));
    }
}
