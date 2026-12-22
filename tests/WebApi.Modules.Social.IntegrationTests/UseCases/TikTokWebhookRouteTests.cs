using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Legal;

namespace soft.square.net.WebApi.Modules.Social.IntegrationTests.UseCases;

/// <summary>TikTok's webhook over the module's route table (in memory; no network): the person removed the app at TikTok.</summary>
public class TikTokWebhookRouteTests : IAsyncLifetime
{
    private const string Key = "fake-client-key";
    private const string Secret = "fake-client-secret";
    private const string OpenId = "open-id-1";
    private const string Path = "/api/social/legal/tiktok/webhook";
    private readonly Harness _h = new();
    private LegalHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        _h.Settings.TikTok.ClientId = Key;
        _h.Settings.TikTok.ClientSecret = Secret;
        _host = await LegalHost.StartAsync(_h);
    }

    public async ValueTask DisposeAsync() { await _host.DisposeAsync(); _h.Dispose(); }

    private Task<HttpResponseMessage> PostAsync(string secret = Secret, string padding = "")
    {
        var body = $$"""{"client_key":"{{Key}}","event":"authorization.removed","user_openid":"{{OpenId}}","content":"{\"reason\":1}","pad":"{{padding}}"}""";
        var stamp = _h.Clock.GetUtcNow().ToUnixTimeSeconds();
        var request = new HttpRequestMessage(HttpMethod.Post, Path) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Add("TikTok-Signature", $"t={stamp},s={TikTokWebhook.Sign(secret, stamp, body)}");
        return _host.Client.SendAsync(request);
    }

    // Saved as TikTok sign-in leaves it: the open id is the account's external id.
    private async Task ConnectAsync()
    {
        var id = Guid.NewGuid();
        var reference = await _h.Secrets.StoreTokenAsync(id, "TOKEN", default);
        await _h.Accounts.AddAsync(SocialAccount.Connect(id, SocialNetworkKeys.TikTok, OpenId, "Creator", reference, "tester", _h.Clock.Now), default);
    }

    private Task<SocialAccount> TheAccountAsync() => _h.Context.Accounts.AsNoTracking().SingleAsync();

    [Fact]
    public async Task A_signed_call_disconnects_the_persons_account()
    {
        await ConnectAsync();

        var response = await PostAsync();

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("{}", await response.Content.ReadAsStringAsync());
        var account = await TheAccountAsync();
        Assert.Equal(AccountStatus.Disconnected, account.Status);
        Assert.Null(account.SecretRef);
    }

    [Fact]
    public async Task A_wrong_signature_is_refused_and_changes_nothing()
    {
        await ConnectAsync();

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await PostAsync(secret: "someone-elses-secret")).StatusCode);

        Assert.Equal(AccountStatus.Connected, (await TheAccountAsync()).Status);
    }

    [Fact]
    public async Task An_oversized_body_is_refused_before_it_is_read()
    {
        var response = await PostAsync(padding: new string('x', 9000));

        Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task The_settings_page_lists_the_address_with_the_others()
    {
        await _h.SetMailboxAsync();
        var urls = (await _h.GetSettings().Handle(new soft.square.net.WebApi.Modules.Social.UseCases.Settings.GetSettingsQuery(), default)).Value.LegalUrls!;
        Assert.Equal("https://news.example" + Path, urls.TikTokWebhookUrl);
    }
}
