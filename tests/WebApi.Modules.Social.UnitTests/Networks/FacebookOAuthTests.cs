using System.Net;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;
using soft.square.net.WebApi.Modules.Social.UnitTests.Support;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Networks;

public class FacebookOAuthTests
{
    private const string AppSecret = "fake-app-secret";

    private static (FacebookOAuth OAuth, StubHandler Handler, CapturingLogger<FacebookOAuth> Log) Make(StubHandler handler)
    {
        var log = new CapturingLogger<FacebookOAuth>();
        var options = new SocialOptions { Facebook = { AppId = "1234", AppSecret = AppSecret, RedirectUri = "https://app.test/social/oauth/facebook", GraphBaseUrl = "https://graph.test", DialogBaseUrl = "https://www.fb.test", ApiVersion = "v99.0" } };
        return (new FacebookOAuth(new StubClients(handler), Options.Create(options), log), handler, log);
    }

    [Fact]
    public void Authorize_url_carries_state_and_an_S256_challenge_but_never_the_secret()
    {
        var (oauth, _, _) = Make(StubHandler.Json(HttpStatusCode.OK, "{}"));
        var challenge = Pkce.Challenge(Pkce.NewVerifier());

        var url = oauth.BuildAuthorizeUrl("state-1", challenge);

        Assert.StartsWith("https://www.fb.test/v99.0/dialog/oauth?", url);
        Assert.Contains("state=state-1", url);
        Assert.Contains("code_challenge=" + challenge, url);
        Assert.Contains("code_challenge_method=S256", url);
        Assert.Contains("client_id=1234", url);
        Assert.Contains("redirect_uri=" + Uri.EscapeDataString("https://app.test/social/oauth/facebook"), url);
        Assert.DoesNotContain(AppSecret, url);
    }

    [Fact]
    public async Task Code_exchange_posts_the_secret_in_the_body_never_in_the_address_and_returns_the_long_lived_token()
    {
        var (oauth, h, _) = Make(StubHandler.Sequence(
            (HttpStatusCode.OK, """{"access_token":"SHORT"}"""),
            (HttpStatusCode.OK, """{"access_token":"LONG"}""")));

        var result = await oauth.ExchangeCodeAsync("the-code", "the-verifier", default);

        Assert.Equal("LONG", result.Value);
        Assert.Equal(2, h.Sent.Count);
        Assert.All(h.Sent, s =>
        {
            Assert.Equal(HttpMethod.Post, s.Method);
            Assert.DoesNotContain(AppSecret, s.Uri.ToString());
            Assert.DoesNotContain("SHORT", s.Uri.ToString());
            Assert.Contains("client_secret=" + AppSecret, s.Body);
        });
        Assert.Contains("code_verifier=the-verifier", h.Sent[0].Body);
        Assert.Contains("fb_exchange_token=SHORT", h.Sent[1].Body);
    }

    [Fact]
    public async Task A_refused_code_fails_without_echoing_it_or_the_secret()
    {
        var (oauth, _, log) = Make(StubHandler.Json(HttpStatusCode.BadRequest, $$$"""{"error":{"message":"bad the-code {{{AppSecret}}}","code":100}}"""));

        var result = await oauth.ExchangeCodeAsync("the-code", "the-verifier", default);

        Assert.False(result.Ok);
        Assert.DoesNotContain("the-code", result.Error!.Message);
        Assert.DoesNotContain(AppSecret, result.Error.Message + log.All);
    }

    [Fact]
    public async Task List_pages_reads_with_a_bearer_header_and_keeps_only_pages_with_tokens()
    {
        var (oauth, h, _) = Make(StubHandler.Json(HttpStatusCode.OK, """{"data":[{"id":"1","name":"A","access_token":"T1"},{"id":"2","name":"B"}]}"""));

        var result = await oauth.ListPagesAsync("USERTOKEN", default);

        var page = Assert.Single(result.Value!);
        Assert.Equal(("1", "A", "T1"), (page.Id, page.Name, page.AccessToken));
        var sent = Assert.Single(h.Sent);
        Assert.Equal("Bearer USERTOKEN", sent.Authorization);
        Assert.DoesNotContain("USERTOKEN", sent.Uri.ToString());
    }
}
