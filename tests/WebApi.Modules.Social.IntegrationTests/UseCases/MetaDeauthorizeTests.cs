using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Stats;
using soft.square.net.WebApi.Modules.Social.UseCases.Legal;

namespace soft.square.net.WebApi.Modules.Social.IntegrationTests.UseCases;

/// <summary>Meta's deauthorize callback over the module's route table (in memory; no network): the person removed the app.</summary>
public class MetaDeauthorizeTests : IAsyncLifetime
{
    private const string UserId = "100000000000001";
    private const string Secret = "fake-app-secret";
    private const string Path = "/api/social/legal/meta/deauthorize";
    private readonly Harness _h = new();
    private readonly Harness _other = new();
    private readonly DeauthAcrossHarnesses _across;
    private LegalHost _host = null!;

    public MetaDeauthorizeTests() => _across = new DeauthAcrossHarnesses(_h, _other);
    public async ValueTask InitializeAsync() => _host = await LegalHost.StartAsync(_h, _across);
    public async ValueTask DisposeAsync() { await _host.DisposeAsync(); _h.Dispose(); _other.Dispose(); }

    private static string Signed(string userId = UserId, string secret = Secret, string algorithm = "HMAC-SHA256") =>
        MetaSignedRequest.Sign($$"""{"algorithm":"{{algorithm}}","issued_at":1766000000,"user_id":"{{userId}}"}""", secret);

    private static async Task<SocialAccount> ConnectAsync(Harness h, string network, string target, string? person)
    {
        var result = await h.Connector.ConnectAsync(network, "TOKEN-" + target, target, default, platformUserId: person);
        Assert.True(result.IsSuccess);
        return await h.Context.Accounts.AsNoTracking().SingleAsync(a => a.Network == network && a.ExternalId == target);
    }

    [Fact]
    public async Task A_signed_request_disconnects_the_persons_accounts_and_forgets_their_tokens_only()
    {
        var mine = await ConnectAsync(_h, SocialNetworkKeys.Facebook, "page-1", UserId);
        var insta = await ConnectAsync(_h, SocialNetworkKeys.Instagram, "ig-1", UserId);
        var others = await ConnectAsync(_h, SocialNetworkKeys.Facebook, "page-2", "100000000000002");
        var noPerson = await ConnectAsync(_h, SocialNetworkKeys.Facebook, "page-3", null);
        var tokenRef = mine.SecretRef!;
        Assert.True(_h.Vault.Holds(tokenRef));

        var response = await _host.PostFormAsync(Signed(), Path);

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("{}", await response.Content.ReadAsStringAsync());
        var after = await _h.Context.Accounts.AsNoTracking().ToListAsync();
        foreach (var id in new[] { mine.Id, insta.Id })
        {
            var a = after.Single(x => x.Id == id);
            Assert.Equal(AccountStatus.Disconnected, a.Status);
            Assert.Null(a.SecretRef);
            Assert.Equal(UserId, a.PlatformUserId); // kept: a later data-deletion request still finds the account
        }
        Assert.False(_h.Vault.Holds(tokenRef));
        Assert.Equal(AccountStatus.Connected, after.Single(x => x.Id == others.Id).Status);
        Assert.NotNull(after.Single(x => x.Id == others.Id).SecretRef);
        Assert.Equal(AccountStatus.Connected, after.Single(x => x.Id == noPerson.Id).Status);
    }

    [Fact]
    public async Task Comments_and_numbers_are_left_alone_that_is_the_data_deletion_flow()
    {
        var account = await ConnectAsync(_h, SocialNetworkKeys.Facebook, "page-1", UserId);
        var post = SocialPost.Draft("story-1", "rev", "ar", SocialNetworkKeys.Facebook, account.Id, "نص", "https://news.test/s", null, Guid.NewGuid(), 1, _h.Clock.Now);
        await _h.Posts.AddAsync(post, default);
        await _h.Comments.AddAsync(SocialComment.Read(post.Id, SocialNetworkKeys.Facebook, "c-1", null, "قارئ", "تعليق", _h.Clock.Now, _h.Clock.Now), default);
        await _h.Metrics.AddAsync(SocialMetric.Start(post.Id, SocialNetworkKeys.Facebook, _h.Clock.Now), default);

        Assert.Equal(System.Net.HttpStatusCode.OK, (await _host.PostFormAsync(Signed(), Path)).StatusCode);

        Assert.Equal(1, await _h.Context.Comments.CountAsync());
        Assert.Equal(1, await _h.Context.Metrics.CountAsync());
        Assert.Equal(0, await _h.Context.DeletionRequests.CountAsync()); // and no deletion request is made
    }

    [Fact]
    public async Task The_person_is_disconnected_in_every_tenant_and_other_peoples_accounts_stay()
    {
        var a = await ConnectAsync(_h, SocialNetworkKeys.Facebook, "page-1", UserId);
        var b = await ConnectAsync(_other, SocialNetworkKeys.Facebook, "page-9", UserId);
        var bystander = await ConnectAsync(_other, SocialNetworkKeys.Facebook, "page-8", "100000000000002");

        await _host.PostFormAsync(Signed(), Path);

        Assert.Equal(AccountStatus.Disconnected, (await _h.Context.Accounts.AsNoTracking().SingleAsync(x => x.Id == a.Id)).Status);
        var others = await _other.Context.Accounts.AsNoTracking().ToListAsync();
        Assert.Equal(AccountStatus.Disconnected, others.Single(x => x.Id == b.Id).Status);
        Assert.Equal(AccountStatus.Connected, others.Single(x => x.Id == bystander.Id).Status);
    }

    [Fact]
    public async Task Repeating_the_callback_changes_nothing_and_is_audited_once()
    {
        await ConnectAsync(_h, SocialNetworkKeys.Facebook, "page-1", UserId);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await _host.PostFormAsync(Signed(), Path)).StatusCode);
        var first = await _h.Context.Accounts.AsNoTracking().SingleAsync();
        var audits = await _h.Context.Audit.CountAsync(x => x.Action == "account.disconnected");

        Assert.Equal(System.Net.HttpStatusCode.OK, (await _host.PostFormAsync(Signed(), Path)).StatusCode);

        var second = await _h.Context.Accounts.AsNoTracking().SingleAsync();
        Assert.Equal(first.Version, second.Version);
        Assert.Equal(first.DisconnectedAt, second.DisconnectedAt);
        Assert.Equal(audits, await _h.Context.Audit.CountAsync(x => x.Action == "account.disconnected"));
    }

    [Fact]
    public async Task An_unknown_person_is_a_200_with_no_changes()
    {
        var account = await ConnectAsync(_h, SocialNetworkKeys.Facebook, "page-1", UserId);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await _host.PostFormAsync(Signed("999999999999"), Path)).StatusCode);
        Assert.Equal(AccountStatus.Connected, (await _h.Context.Accounts.AsNoTracking().SingleAsync(a => a.Id == account.Id)).Status);
    }

    [Fact]
    public async Task An_account_of_the_tenants_own_app_is_not_touched()
    {
        var own = SocialAccount.Connect(Guid.NewGuid(), SocialNetworkKeys.Facebook, "page-own", "Own", "vault:own", "user-1", _h.Clock.Now, ownApp: true, platformUserId: UserId);
        await _h.Accounts.AddAsync(own, default);
        await _host.PostFormAsync(Signed(), Path);
        Assert.Equal(AccountStatus.Connected, (await _h.Context.Accounts.AsNoTracking().SingleAsync(a => a.Id == own.Id)).Status);
    }

    [Fact]
    public async Task The_audit_names_the_network_only_never_the_person_or_the_token()
    {
        await ConnectAsync(_h, SocialNetworkKeys.Facebook, "page-1", UserId);
        await _host.PostFormAsync(Signed(), Path);
        var detail = string.Join("|", (await _h.Context.Audit.AsNoTracking().Where(a => a.Action == "account.disconnected").ToListAsync()).Select(a => a.Detail));
        Assert.Contains("facebook", detail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(UserId, detail);
        Assert.DoesNotContain("TOKEN-page-1", detail);
    }

    [Fact]
    public async Task A_bad_signature_algorithm_or_shape_is_a_400_and_nothing_changes()
    {
        var account = await ConnectAsync(_h, SocialNetworkKeys.Facebook, "page-1", UserId);
        var tampered = Signed().Split('.')[0] + "." + Signed("999").Split('.')[1];
        foreach (var bad in new[] { Signed(secret: "wrong"), tampered, Signed(algorithm: "HMAC-SHA1"), MetaSignedRequest.Sign("""{"algorithm":"HMAC-SHA256"}""", Secret), "garbage", "." })
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await _host.PostFormAsync(bad, Path)).StatusCode);
        Assert.Equal(AccountStatus.Connected, (await _h.Context.Accounts.AsNoTracking().SingleAsync(a => a.Id == account.Id)).Status);
    }

    [Fact]
    public async Task Only_a_small_form_post_is_taken_and_nothing_is_open_to_a_get()
    {
        var json = await _host.Client.PostAsync(Path, new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
        var big = await _host.PostFormAsync(new string('a', Web.Legal.ReceiveMetaDeletion.MaxBody + 1), Path);
        var empty = await _host.Client.PostAsync(Path, new FormUrlEncodedContent(new Dictionary<string, string>()));
        Assert.Equal(System.Net.HttpStatusCode.UnsupportedMediaType, json.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.MethodNotAllowed, (await _host.Client.GetAsync(Path)).StatusCode);
    }

    [Fact]
    public async Task Without_an_app_secret_the_answer_is_503()
    {
        _h.Settings.Facebook.AppSecret = "";
        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, (await _host.PostFormAsync(Signed(secret: "x"), Path)).StatusCode);
    }

    [Fact]
    public async Task A_tenant_that_fails_is_a_503_so_Meta_is_not_told_it_is_done()
    {
        await ConnectAsync(_h, SocialNetworkKeys.Facebook, "page-1", UserId);
        _across.FailWith = new InvalidOperationException("tenant 2 is down: TOKEN-page-1");
        var response = await _host.PostFormAsync(Signed(), Path);
        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("TOKEN", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_settings_page_lists_the_address_with_the_others()
    {
        await _h.SetMailboxAsync();
        var urls = (await _h.GetSettings().Handle(new soft.square.net.WebApi.Modules.Social.UseCases.Settings.GetSettingsQuery(), default)).Value.LegalUrls!;
        Assert.Equal("https://news.example/api/social/legal/meta/deauthorize", urls.MetaDeauthorizeCallbackUrl);
    }
}
