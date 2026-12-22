using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>
/// The Facebook sign-in's server side: the authorize address (state and PKCE challenge), the code exchange and the Page list.
/// The platform's app id and secret come from settings; the secret and every token travel in a POST body or the
/// <c>Authorization</c> header, never in an address, and the messages of failures are cleaned of them.
/// </summary>
public sealed class FacebookOAuth(IHttpClientFactory clients, IOptions<SocialOptions> options, ILogger<FacebookOAuth> log) : IFacebookOAuth
{
    public string BuildAuthorizeUrl(string state, string codeChallenge) => BuildAuthorizeUrl(state, codeChallenge, null, null);

    /// <summary>The same dialog with other permissions and another redirect address (Instagram's login uses the same Meta app).</summary>
    public string BuildAuthorizeUrl(string state, string codeChallenge, string? scopes, string? redirectUri)
    {
        var o = options.Value.Facebook;
        var query = new Dictionary<string, string>
        {
            ["client_id"] = o.AppId, ["redirect_uri"] = redirectUri ?? o.RedirectUri, ["state"] = state, ["response_type"] = "code",
            ["scope"] = scopes ?? o.Scopes, ["code_challenge"] = codeChallenge, ["code_challenge_method"] = "S256"
        };
        return $"{o.DialogBaseUrl.TrimEnd('/')}/{o.ApiVersion.Trim('/')}/dialog/oauth?" +
               string.Join('&', query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
    }

    public Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct) => ExchangeCodeAsync(code, codeVerifier, null, ct);

    public async Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, string? redirectUri, CancellationToken ct)
    {
        var o = options.Value.Facebook;
        var short1 = await PostAsync("oauth/access_token", new Dictionary<string, string>
        {
            ["client_id"] = o.AppId, ["client_secret"] = o.AppSecret, ["redirect_uri"] = redirectUri ?? o.RedirectUri, ["code"] = code, ["code_verifier"] = codeVerifier
        }, ct, code, codeVerifier);
        if (!short1.Ok) return NetworkOutcome<string>.Fail(short1.Error!.Kind, short1.Error.Message, short1.Error.RetryAfter);
        var shortToken = NetworkHttp.String(short1.Value!.RootElement, "access_token");
        if (shortToken is null) return NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, "Facebook did not return an access token.");

        var long1 = await PostAsync("oauth/access_token", new Dictionary<string, string>
        {
            ["grant_type"] = "fb_exchange_token", ["client_id"] = o.AppId, ["client_secret"] = o.AppSecret, ["fb_exchange_token"] = shortToken
        }, ct, shortToken);
        if (!long1.Ok) return NetworkOutcome<string>.Fail(long1.Error!.Kind, long1.Error.Message, long1.Error.RetryAfter);
        var longToken = NetworkHttp.String(long1.Value!.RootElement, "access_token");
        return longToken is null
            ? NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, "Facebook did not return a long-lived token.")
            : NetworkOutcome<string>.Success(longToken);
    }

    public async Task<NetworkOutcome<IReadOnlyList<FacebookPage>>> ListPagesAsync(string userToken, CancellationToken ct)
    {
        var o = options.Value.Facebook;
        NetworkReply reply;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{o.GraphBaseUrl.TrimEnd('/')}/{o.ApiVersion.Trim('/')}/me/accounts?fields=id,name,access_token&limit=100");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", userToken);
            reply = await NetworkHttp.SendAsync(clients.CreateClient(FacebookNetwork.ClientName), request, ct);
        }
        catch (NetworkDown)
        {
            return NetworkOutcome<IReadOnlyList<FacebookPage>>.Fail(NetworkErrorKind.Unavailable, "Facebook could not be reached. Try again later.");
        }
        if (!reply.IsSuccess || reply.Json is null) return GraphErrors.Fail<IReadOnlyList<FacebookPage>>(reply, userToken, o.AppSecret, log);

        var pages = new List<FacebookPage>();
        if (reply.Json.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            foreach (var item in data.EnumerateArray())
                if (NetworkHttp.String(item, "id") is { } id && NetworkHttp.String(item, "access_token") is { } token)
                    pages.Add(new FacebookPage(id, NetworkHttp.String(item, "name") ?? id, token));
        return NetworkOutcome<IReadOnlyList<FacebookPage>>.Success(pages);
    }

    /// <summary>The person's id in this app: <c>GET /me?fields=id</c> with their token in the header.</summary>
    public async Task<NetworkOutcome<string>> GetUserIdAsync(string userToken, CancellationToken ct)
    {
        var o = options.Value.Facebook;
        NetworkReply reply;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{o.GraphBaseUrl.TrimEnd('/')}/{o.ApiVersion.Trim('/')}/me?fields=id");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", userToken);
            reply = await NetworkHttp.SendAsync(clients.CreateClient(FacebookNetwork.ClientName), request, ct);
        }
        catch (NetworkDown)
        {
            return NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "Facebook could not be reached. Try again later.");
        }
        if (!reply.IsSuccess || reply.Json is null) return GraphErrors.Fail<string>(reply, userToken, o.AppSecret, log);
        return NetworkHttp.String(reply.Json.RootElement, "id") is { } id
            ? NetworkOutcome<string>.Success(id)
            : NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, "Facebook did not return the user's id.");
    }

    private async Task<NetworkOutcome<JsonDocument>> PostAsync(string path, Dictionary<string, string> form, CancellationToken ct, params string[] secrets)
    {
        var o = options.Value.Facebook;
        NetworkReply reply;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{o.GraphBaseUrl.TrimEnd('/')}/{o.ApiVersion.Trim('/')}/{path}") { Content = new FormUrlEncodedContent(form) };
            reply = await NetworkHttp.SendAsync(clients.CreateClient(FacebookNetwork.ClientName), request, ct);
        }
        catch (NetworkDown)
        {
            return NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.Unavailable, "Facebook could not be reached. Try again later.");
        }
        if (reply.IsSuccess && reply.Json is not null && NetworkHttp.Child(reply.Json.RootElement, "error") is null) return NetworkOutcome<JsonDocument>.Success(reply.Json);
        var failed = GraphErrors.Fail<JsonDocument>(reply, secrets.FirstOrDefault(), o.AppSecret, log);
        // A refused code or token is the user's to fix by signing in again, not "this Page's access".
        return failed.Error!.Kind == NetworkErrorKind.Token
            ? NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.Rejected, "Facebook did not accept the sign-in. Start it again.")
            : failed;
    }
}
