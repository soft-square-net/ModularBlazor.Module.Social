using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>
/// Revokes a token at X, LinkedIn, TikTok and Google (YouTube) with each network's documented revoke call. The app that issued the token (the platform's or the tenant's
/// own) signs the call. No token and no secret is ever logged or put in an error message. A network that answers "invalid token" has nothing left to revoke: that counts
/// as done. The endpoints come from <see cref="SocialOptions"/>; they follow the networks' public documentation and were never called against a live service here.
/// </summary>
public sealed class TokenRevoker(IHttpClientFactory clients, IOptions<SocialOptions> options, IAppCredentials apps, AppSelection selection, ILogger<TokenRevoker> log) : ITokenRevoker
{
    public bool Supports(string network) => network is SocialNetworkKeys.X or SocialNetworkKeys.LinkedIn or SocialNetworkKeys.TikTok or SocialNetworkKeys.YouTube;

    public async Task<NetworkOutcome<bool>> RevokeAsync(string network, string token, bool ownApp, CancellationToken ct)
    {
        if (!Supports(network)) return NetworkOutcome<bool>.Success(true);
        selection.Use(ownApp);
        var app = await apps.ResolveAsync(network, ct);
        if (app is null) return NetworkOutcome<bool>.Fail(NetworkErrorKind.Rejected, NetworkHttp.NoApp);

        var o = options.Value;
        NetworkReply reply;
        try
        {
            using var request = Build(network, token, app, o);
            reply = await NetworkHttp.SendAsync(clients.CreateClient(ClientName(network)), request, ct);
        }
        catch (NetworkDown)
        {
            return NetworkOutcome<bool>.Fail(NetworkErrorKind.Unavailable, "The network could not be reached.");
        }

        if (reply.IsSuccess) return NetworkOutcome<bool>.Success(true);
        if (reply.Status >= 500) return NetworkOutcome<bool>.Fail(NetworkErrorKind.Unavailable, "The network had a problem.");
        if (reply.Status == 429) return NetworkOutcome<bool>.Fail(NetworkErrorKind.RateLimited, "The network asked to slow down.");
        // RFC 7009: a token that is already invalid is answered 200; some networks answer 400/401 for it. Treat 401 as "already invalid".
        if (reply.Status == 401) return NetworkOutcome<bool>.Fail(NetworkErrorKind.Token, "The token is no longer valid.");
        log.LogWarning("{Network} refused the token revoke with {Status}", network, reply.Status);
        return NetworkOutcome<bool>.Fail(NetworkErrorKind.Rejected, "The network did not accept the revoke.");
    }

    private static string ClientName(string network) => network switch
    {
        SocialNetworkKeys.X => XNetwork.ClientName,
        SocialNetworkKeys.LinkedIn => LinkedInNetwork.ClientName,
        SocialNetworkKeys.TikTok => TikTokNetwork.ClientName,
        _ => YouTubeNetwork.ClientName
    };

    private static HttpRequestMessage Build(string network, string token, AppCredential app, SocialOptions o)
    {
        switch (network)
        {
            case SocialNetworkKeys.X:
            {
                // X: form body token + client_id, the confidential client's secret in the Basic header.
                var request = new HttpRequestMessage(HttpMethod.Post, o.X.RevokeUrl)
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token, ["token_type_hint"] = "refresh_token", ["client_id"] = app.ClientId })
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(app.ClientId + ":" + app.ClientSecret)));
                return request;
            }
            case SocialNetworkKeys.LinkedIn:
                return new HttpRequestMessage(HttpMethod.Post, o.LinkedIn.RevokeUrl)
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["client_id"] = app.ClientId, ["client_secret"] = app.ClientSecret, ["token"] = token })
                };
            case SocialNetworkKeys.TikTok:
                return new HttpRequestMessage(HttpMethod.Post, o.TikTok.RevokeUrl)
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["client_key"] = app.ClientId, ["client_secret"] = app.ClientSecret, ["token"] = token })
                };
            default: // Google
                return new HttpRequestMessage(HttpMethod.Post, o.YouTube.RevokeUrl)
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token, ["token_type_hint"] = "refresh_token" })
                };
        }
    }
}
