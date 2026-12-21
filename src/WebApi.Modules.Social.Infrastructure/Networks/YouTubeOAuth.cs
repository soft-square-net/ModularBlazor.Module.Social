using soft.square.net.WebApi.Modules.Social.Core;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>
/// The Google sign-in's server side for a YouTube channel: the authorize address (state and PKCE challenge; offline access, so
/// Google returns a refresh token) and the code exchange. The client secret, the code and every token travel in a POST body,
/// never in an address, and failure messages are cleaned of them. The module keeps only the refresh token.
/// </summary>
public sealed class YouTubeOAuth(IHttpClientFactory clients, IOptions<SocialOptions> options, ILogger<YouTubeOAuth> log, IAppCredentials? apps = null) : IYouTubeOAuth
{
    public string BuildAuthorizeUrl(string state, string codeChallenge, string? clientId = null)
    {
        var o = options.Value.YouTube;
        var query = new Dictionary<string, string>
        {
            ["client_id"] = clientId ?? o.ClientId, ["redirect_uri"] = o.RedirectUri, ["response_type"] = "code", ["scope"] = o.Scopes, ["state"] = state,
            ["code_challenge"] = codeChallenge, ["code_challenge_method"] = "S256", ["access_type"] = "offline", ["prompt"] = "consent",
            ["include_granted_scopes"] = "true"
        };
        return o.AuthorizeUrl + "?" + string.Join('&', query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
    }

    public async Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct)
    {
        var o = options.Value.YouTube;
        var app = await NetworkHttp.AppAsync(apps, options.Value, SocialNetworkKeys.YouTube, ct);
        if (app is null) return NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, NetworkHttp.NoApp);
        NetworkReply reply;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, o.TokenUrl)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code", ["code"] = code, ["code_verifier"] = codeVerifier, ["client_id"] = app.ClientId,
                    ["client_secret"] = app.ClientSecret, ["redirect_uri"] = o.RedirectUri
                })
            };
            reply = await NetworkHttp.SendAsync(clients.CreateClient(YouTubeNetwork.ClientName), request, ct);
        }
        catch (NetworkDown)
        {
            return NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "Google could not be reached. Try again later.");
        }

        if (reply.Status >= 500) return NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "Google had a problem. Try again later.");
        if (!reply.IsSuccess || reply.Json is null)
        {
            log.LogWarning("Google token exchange failed with {Status}", reply.Status);
            return NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, "Google did not accept the sign-in. Start it again.");
        }
        var refresh = NetworkHttp.String(reply.Json.RootElement, "refresh_token");
        return string.IsNullOrEmpty(refresh)
            ? NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, "Google did not return a refresh token. Remove this app's access in the Google account and sign in again.")
            : NetworkOutcome<string>.Success(refresh);
    }
}
