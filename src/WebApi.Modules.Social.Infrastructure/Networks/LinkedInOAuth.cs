using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>The LinkedIn sign-in's server side (authorization code, confidential client). The secret and the code go in a POST body, never in an address; only the refresh token is kept.</summary>
public sealed class LinkedInOAuth(IHttpClientFactory clients, IOptions<SocialOptions> options, ILogger<LinkedInOAuth> log, IAppCredentials apps) : ILinkedInOAuth
{
    public async Task<string?> BuildAuthorizeUrlAsync(string state, CancellationToken ct)
    {
        var o = options.Value.LinkedIn;
        if (await apps.ResolveAsync(SocialNetworkKeys.LinkedIn, ct) is not { } app) return null;
        var query = new Dictionary<string, string>
        {
            ["response_type"] = "code", ["client_id"] = app.ClientId, ["redirect_uri"] = o.RedirectUri, ["scope"] = o.Scopes, ["state"] = state
        };
        return o.AuthorizeUrl + "?" + string.Join('&', query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
    }

    public async Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, CancellationToken ct)
    {
        var o = options.Value.LinkedIn;
        if (await apps.ResolveAsync(SocialNetworkKeys.LinkedIn, ct) is not { } app) return NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, NetworkHttp.NoApp);
        NetworkReply reply;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, o.TokenUrl)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code", ["code"] = code, ["client_id"] = app.ClientId, ["client_secret"] = app.ClientSecret, ["redirect_uri"] = o.RedirectUri
                })
            };
            reply = await NetworkHttp.SendAsync(clients.CreateClient(LinkedInNetwork.ClientName), request, ct);
        }
        catch (NetworkDown) { return NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "LinkedIn could not be reached. Try again later."); }

        if (reply.Status >= 500) return NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "LinkedIn had a problem. Try again later.");
        if (!reply.IsSuccess || reply.Json is null)
        {
            log.LogWarning("LinkedIn token exchange failed with {Status}", reply.Status);
            return NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, "LinkedIn did not accept the sign-in. Start it again.");
        }
        var refresh = NetworkHttp.String(reply.Json.RootElement, "refresh_token");
        return string.IsNullOrEmpty(refresh)
            ? NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, "LinkedIn gave no refresh token: the app's access tier does not allow one (programmatic refresh tokens are for approved apps). Posting needs it.")
            : NetworkOutcome<string>.Success(refresh);
    }
}
