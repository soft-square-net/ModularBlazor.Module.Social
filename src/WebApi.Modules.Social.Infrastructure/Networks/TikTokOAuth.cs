using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>The TikTok sign-in's server side (authorization code with PKCE). TikTok calls the client id the "client key". Secret, code and verifier go in a POST body; only the refresh token is kept.</summary>
public sealed class TikTokOAuth(IHttpClientFactory clients, IOptions<SocialOptions> options, ILogger<TikTokOAuth> log, IAppCredentials apps) : ITikTokOAuth
{
    public async Task<string?> BuildAuthorizeUrlAsync(string state, string codeChallenge, CancellationToken ct)
    {
        var o = options.Value.TikTok;
        if (await apps.ResolveAsync(SocialNetworkKeys.TikTok, ct) is not { } app) return null;
        var query = new Dictionary<string, string>
        {
            ["client_key"] = app.ClientId, ["response_type"] = "code", ["scope"] = o.Scopes, ["redirect_uri"] = o.RedirectUri, ["state"] = state,
            ["code_challenge"] = codeChallenge, ["code_challenge_method"] = "S256"
        };
        return o.AuthorizeUrl + "?" + string.Join('&', query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
    }

    public async Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct)
    {
        var o = options.Value.TikTok;
        if (await apps.ResolveAsync(SocialNetworkKeys.TikTok, ct) is not { } app) return NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, NetworkHttp.NoApp);
        NetworkReply reply;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, o.TokenUrl)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_key"] = app.ClientId, ["client_secret"] = app.ClientSecret, ["code"] = code, ["grant_type"] = "authorization_code",
                    ["redirect_uri"] = o.RedirectUri, ["code_verifier"] = codeVerifier
                })
            };
            reply = await NetworkHttp.SendAsync(clients.CreateClient(TikTokNetwork.ClientName), request, ct);
        }
        catch (NetworkDown) { return NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "TikTok could not be reached. Try again later."); }

        if (reply.Status >= 500) return NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "TikTok had a problem. Try again later.");
        if (!reply.IsSuccess || reply.Json is null)
        {
            log.LogWarning("TikTok token exchange failed with {Status}", reply.Status);
            return NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, "TikTok did not accept the sign-in. Start it again.");
        }
        var refresh = NetworkHttp.String(reply.Json.RootElement, "refresh_token");
        return string.IsNullOrEmpty(refresh)
            ? NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, "TikTok returned no refresh token. Start it again.")
            : NetworkOutcome<string>.Success(refresh);
    }
}
