using soft.square.net.WebApi.Modules.Social.Core;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>
/// The X sign-in's server side (OAuth 2.0 authorization code with PKCE, a confidential client): the authorize address and the code exchange. The client secret
/// goes in the Basic header and the code and verifier in a POST body, never in an address; failure messages are cleaned. Only the refresh token is kept.
/// </summary>
public sealed class XOAuth(IHttpClientFactory clients, IOptions<SocialOptions> options, ILogger<XOAuth> log, IAppCredentials? apps = null) : IXOAuth
{
    public string BuildAuthorizeUrl(string state, string codeChallenge, string? clientId = null)
    {
        var o = options.Value.X;
        var query = new Dictionary<string, string>
        {
            ["response_type"] = "code", ["client_id"] = clientId ?? o.ClientId, ["redirect_uri"] = o.RedirectUri, ["scope"] = o.Scopes, ["state"] = state,
            ["code_challenge"] = codeChallenge, ["code_challenge_method"] = "S256"
        };
        return o.AuthorizeUrl + "?" + string.Join('&', query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
    }

    public async Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct)
    {
        var o = options.Value.X;
        var app = await NetworkHttp.AppAsync(apps, options.Value, SocialNetworkKeys.X, ct);
        if (app is null) return NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, NetworkHttp.NoApp);
        NetworkReply reply;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, o.TokenUrl)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code", ["code"] = code, ["code_verifier"] = codeVerifier, ["client_id"] = app.ClientId, ["redirect_uri"] = o.RedirectUri
                })
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(app.ClientId + ":" + app.ClientSecret)));
            reply = await NetworkHttp.SendAsync(clients.CreateClient(XNetwork.ClientName), request, ct);
        }
        catch (NetworkDown)
        {
            return NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "X could not be reached. Try again later.");
        }

        if (reply.Status >= 500) return NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "X had a problem. Try again later.");
        if (!reply.IsSuccess || reply.Json is null)
        {
            log.LogWarning("X token exchange failed with {Status}", reply.Status);
            return NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, "X did not accept the sign-in. Start it again.");
        }
        var refresh = NetworkHttp.String(reply.Json.RootElement, "refresh_token");
        return string.IsNullOrEmpty(refresh)
            ? NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, "X did not return a refresh token (the offline.access permission is needed). Start it again.")
            : NetworkOutcome<string>.Success(refresh);
    }
}
