using System.Net;
using Microsoft.Extensions.Options;
using NSubstitute;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;
using soft.square.net.WebApi.Modules.Social.UnitTests.Support;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Legal;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Security;

/// <summary>TikTok's <c>authorization.removed</c> webhook: the signature is checked first, the timestamp, the event and the app after it.</summary>
public class TikTokWebhookTests
{
    private const string Secret = "tiktok-test-secret";
    private const string Key = "tt-key";
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static string Body(string openId = "open-1", int reason = 1, string evt = "authorization.removed", string key = Key) =>
        $$"""{"client_key":"{{key}}","event":"{{evt}}","create_time":1,"user_openid":"{{openId}}","content":"{\"reason\": {{reason}} }"}""";

    private static string Header(string body, long? t = null, string secret = Secret)
    {
        var stamp = t ?? Now.ToUnixTimeSeconds();
        return $"t={stamp},s={TikTokWebhook.Sign(secret, stamp, body)}";
    }

    private static bool Read(string? header, string body, out TikTokRemoval? removal, out string refusal, string secret = Secret) =>
        TikTokWebhook.TryRead(header, body, Key, secret, Now, TimeSpan.FromMinutes(5), out removal, out refusal);

    [Fact]
    public void A_good_signature_gives_the_open_id_and_the_reason()
    {
        var body = Body("open-77", reason: 2);
        Assert.True(Read(Header(body), body, out var removal, out _));
        Assert.Equal(new TikTokRemoval("open-77", 2), removal);
    }

    [Fact]
    public void The_documented_header_shape_is_t_comma_s()
    {
        var body = Body();
        var header = Header(body);
        Assert.StartsWith("t=", header);
        Assert.Contains(",s=", header);
        Assert.Equal(64, header.Split("s=")[1].Length); // SHA-256 in hex
    }

    [Theory]
    [InlineData("other-secret", "bad-signature")]
    [InlineData("tamper", "bad-signature")]
    [InlineData("none", "no-signature")]
    [InlineData("garbage", "malformed-signature")]
    public void A_wrong_missing_or_malformed_signature_is_refused(string what, string reason)
    {
        var body = Body();
        var header = what switch
        {
            "other-secret" => Header(body, secret: "x"),
            "tamper" => Header(body),
            "none" => null,
            _ => "not a signature"
        };
        if (what == "tamper") body = Body("someone-else");
        Assert.False(Read(header, body, out var removal, out var refusal));
        Assert.Null(removal);
        Assert.Equal(reason, refusal);
    }

    [Fact]
    public void A_signature_from_long_ago_is_refused_even_when_it_matches()
    {
        var body = Body();
        Assert.False(Read(Header(body, Now.AddMinutes(-30).ToUnixTimeSeconds()), body, out _, out var refusal));
        Assert.Equal("stale", refusal);
    }

    [Fact]
    public void Another_event_or_another_app_is_refused_after_the_signature_passes()
    {
        var other = Body(evt: "video.upload.failed");
        Assert.False(Read(Header(other), other, out _, out var r1)); Assert.Equal("other-event", r1);
        var app = Body(key: "someone-elses-app");
        Assert.False(Read(Header(app), app, out _, out var r2)); Assert.Equal("other-app", r2);
    }

    [Fact]
    public void Without_a_client_secret_nothing_is_read()
    {
        var body = Body();
        Assert.False(Read(Header(body), body, out _, out var refusal, secret: ""));
        Assert.Equal("not-configured", refusal);
    }

    [Fact]
    public void A_body_that_is_not_json_is_refused_only_after_its_signature_is_good()
    {
        const string body = "not json";
        Assert.False(Read(Header(body), body, out _, out var refusal));
        Assert.Equal("bad-body", refusal);
    }

    private sealed class Recorder : IMetaDeauthorization, IMetaErasure
    {
        public List<string> Calls { get; } = [];
        public Task<int> DisconnectAsync(IReadOnlyCollection<string> networks, string platformUserId, CancellationToken ct, bool byExternalId = false)
        { Calls.Add($"disconnect:{string.Join(',', networks)}:{platformUserId}:{byExternalId}"); return Task.FromResult(1); }
        public Task<ErasureResult> EraseAsync(IReadOnlyCollection<string> networks, string platformUserId, CancellationToken ct, bool byExternalId = false)
        { Calls.Add($"erase:{string.Join(',', networks)}:{platformUserId}:{byExternalId}"); return Task.FromResult(ErasureResult.None); }
    }

    private static TikTokWebhookService Service(Recorder recorder, string secret = Secret)
    {
        var options = new SocialOptions();
        options.TikTok.ClientId = Key; options.TikTok.ClientSecret = secret;
        var clock = Substitute.For<TimeProvider>();
        clock.GetUtcNow().Returns(Now);
        return new TikTokWebhookService(recorder, recorder, Options.Create(options), clock, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
    }

    [Theory]
    [InlineData(1, "disconnect:tiktok:open-1:True")]
    [InlineData(4, "disconnect:tiktok:open-1:True")]
    [InlineData(2, "erase:tiktok:open-1:True")] // the TikTok account was deleted: comments and numbers go too
    public async Task The_reason_picks_between_disconnecting_and_erasing(int reason, string expected)
    {
        var recorder = new Recorder();
        var body = Body(reason: reason);
        Assert.Equal(TikTokWebhookOutcome.Done, await Service(recorder).ReceiveAsync(Header(body), body, default));
        Assert.Equal([expected], recorder.Calls);
    }

    [Fact]
    public async Task A_bad_signature_changes_nothing_and_no_secret_is_needed_to_say_so()
    {
        var recorder = new Recorder();
        var body = Body();
        Assert.Equal(TikTokWebhookOutcome.Invalid, await Service(recorder).ReceiveAsync(Header(body, secret: "x"), body, default));
        Assert.Equal(TikTokWebhookOutcome.NotConfigured, await Service(recorder, secret: "").ReceiveAsync(Header(body), body, default));
        Assert.Empty(recorder.Calls);
    }
}

/// <summary>The revoke call each network documents, as sent (to a stub: no network is touched), and the retry schedule.</summary>
public class TokenRevokerTests
{
    private static (TokenRevoker Revoker, StubHandler Handler) Make(HttpStatusCode status = HttpStatusCode.OK, string json = "{}", bool down = false)
    {
        var options = new SocialOptions();
        options.X.ClientId = "x-id"; options.X.ClientSecret = "x-secret";
        options.LinkedIn.ClientId = "li-id"; options.LinkedIn.ClientSecret = "li-secret";
        options.TikTok.ClientId = "tt-id"; options.TikTok.ClientSecret = "tt-secret";
        options.YouTube.ClientId = "g-id"; options.YouTube.ClientSecret = "g-secret";
        var handler = StubHandler.Json(status, json);
        var apps = Substitute.For<IAppCredentials>();
        apps.ResolveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ci => Task.FromResult(AppCredentials.Platform(ci.Arg<string>(), options)));
        HttpMessageHandler used = down ? new DownHandler() : handler;
        return (new TokenRevoker(new StubClients(used), Options.Create(options), apps, new AppSelection(), Microsoft.Extensions.Logging.Abstractions.NullLogger<TokenRevoker>.Instance), handler);
    }

    [Fact]
    public async Task TikTok_gets_client_key_client_secret_and_token_as_a_form()
    {
        var (revoker, handler) = Make();
        var result = await revoker.RevokeAsync(SocialNetworkKeys.TikTok, "the-token", false, default);
        Assert.True(result.Ok);
        var sent = Assert.Single(handler.Sent);
        Assert.Equal("https://open.tiktokapis.com/v2/oauth/revoke/", sent.Uri.ToString());
        Assert.Equal("application/x-www-form-urlencoded", sent.ContentType);
        Assert.Contains("client_key=tt-id", sent.Body); Assert.Contains("client_secret=tt-secret", sent.Body); Assert.Contains("token=the-token", sent.Body);
    }

    [Fact]
    public async Task X_sends_the_secret_in_the_Basic_header_not_in_the_body()
    {
        var (revoker, handler) = Make();
        Assert.True((await revoker.RevokeAsync(SocialNetworkKeys.X, "the-token", false, default)).Ok);
        var sent = Assert.Single(handler.Sent);
        Assert.Equal("https://api.x.com/2/oauth2/revoke", sent.Uri.ToString());
        Assert.StartsWith("Basic ", sent.Authorization);
        Assert.DoesNotContain("x-secret", sent.Body);
        Assert.Contains("token=the-token", sent.Body);
    }

    [Fact]
    public async Task Google_and_LinkedIn_use_their_own_endpoints()
    {
        var (google, g) = Make();
        Assert.True((await google.RevokeAsync(SocialNetworkKeys.YouTube, "t", false, default)).Ok);
        Assert.Equal("https://oauth2.googleapis.com/revoke", g.Sent[0].Uri.ToString());
        var (linkedIn, l) = Make();
        Assert.True((await linkedIn.RevokeAsync(SocialNetworkKeys.LinkedIn, "t", false, default)).Ok);
        Assert.Equal("https://www.linkedin.com/oauth/v2/revoke", l.Sent[0].Uri.ToString());
        Assert.Contains("client_secret=li-secret", l.Sent[0].Body);
    }

    [Fact]
    public async Task Telegram_and_Meta_are_not_revoked_there_and_no_call_is_made()
    {
        var (revoker, handler) = Make();
        Assert.False(revoker.Supports(SocialNetworkKeys.Telegram));
        Assert.False(revoker.Supports(SocialNetworkKeys.Facebook));
        Assert.True((await revoker.RevokeAsync(SocialNetworkKeys.Telegram, "t", false, default)).Ok);
        Assert.Empty(handler.Sent);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, NetworkErrorKind.Unavailable)]
    [InlineData(HttpStatusCode.TooManyRequests, NetworkErrorKind.RateLimited)]
    [InlineData(HttpStatusCode.Unauthorized, NetworkErrorKind.Token)]
    [InlineData(HttpStatusCode.BadRequest, NetworkErrorKind.Rejected)]
    public async Task A_refusal_is_told_apart_by_kind_and_never_carries_the_token(HttpStatusCode status, NetworkErrorKind kind)
    {
        var (revoker, _) = Make(status, """{"error":"secret-token-in-body"}""");
        var result = await revoker.RevokeAsync(SocialNetworkKeys.X, "secret-token", false, default);
        Assert.False(result.Ok);
        Assert.Equal(kind, result.Error!.Kind);
        Assert.DoesNotContain("secret-token", result.Error.Message);
    }

    [Fact]
    public async Task An_unreachable_network_is_unavailable_not_an_exception()
    {
        var (revoker, _) = Make(down: true);
        var result = await revoker.RevokeAsync(SocialNetworkKeys.YouTube, "t", false, default);
        Assert.Equal(NetworkErrorKind.Unavailable, result.Error!.Kind);
        Assert.DoesNotContain("googleapis", result.Error.Message);
    }

    [Fact]
    public async Task Without_the_app_there_is_nothing_to_sign_with_and_no_call_is_made()
    {
        var options = new SocialOptions(); // no client id or secret at all
        var handler = StubHandler.Json(HttpStatusCode.OK, "{}");
        var apps = Substitute.For<IAppCredentials>();
        apps.ResolveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<AppCredential?>(null));
        var revoker = new TokenRevoker(new StubClients(handler), Options.Create(options), apps, new AppSelection(), Microsoft.Extensions.Logging.Abstractions.NullLogger<TokenRevoker>.Instance);
        Assert.Equal(NetworkErrorKind.Rejected, (await revoker.RevokeAsync(SocialNetworkKeys.X, "t", true, default)).Error!.Kind);
        Assert.Empty(handler.Sent);
    }
}

public class PendingRevocationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_wait_doubles_from_fifteen_minutes_and_stops_at_a_day()
    {
        Assert.Equal(TimeSpan.FromMinutes(15), PendingRevocation.Backoff(1));
        Assert.Equal(TimeSpan.FromMinutes(30), PendingRevocation.Backoff(2));
        Assert.Equal(TimeSpan.FromMinutes(120), PendingRevocation.Backoff(4));
        Assert.Equal(TimeSpan.FromHours(24), PendingRevocation.Backoff(20));
    }

    [Fact]
    public void The_last_allowed_try_says_so_and_the_error_is_clipped()
    {
        var item = PendingRevocation.Queue(Guid.NewGuid(), SocialNetworkKeys.X, "ref", false, new string('e', 500), Now);
        Assert.Equal(1, item.Attempts);
        Assert.Equal(PendingRevocation.ErrorLength, item.LastError!.Length);
        Assert.Equal(Now.AddMinutes(15), item.NextAttemptAt);
        for (var i = item.Attempts + 1; i < PendingRevocation.MaxAttempts; i++) Assert.False(item.Failed("unavailable", Now));
        Assert.True(item.Failed("unavailable", Now));
    }
}
