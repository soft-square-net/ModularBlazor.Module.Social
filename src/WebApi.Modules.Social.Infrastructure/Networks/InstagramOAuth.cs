using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>
/// The Meta business login for Instagram: the Facebook sign-in's dialog and code exchange of the same Meta app (<see cref="FacebookOAuth"/>), with the Instagram
/// permissions and the Instagram callback page, and a list of the Instagram professional accounts linked to the user's Pages. Secrets and tokens travel in a
/// body or the Authorization header, never in an address.
/// </summary>
public sealed class InstagramOAuth(FacebookOAuth facebook, IHttpClientFactory clients, IOptions<SocialOptions> options, ILogger<InstagramOAuth> log) : IInstagramOAuth
{
    public string BuildAuthorizeUrl(string state, string codeChallenge) =>
        facebook.BuildAuthorizeUrl(state, codeChallenge, options.Value.Instagram.Scopes, options.Value.Instagram.RedirectUri);

    public Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct) =>
        facebook.ExchangeCodeAsync(code, codeVerifier, options.Value.Instagram.RedirectUri, ct);

    public Task<NetworkOutcome<string>> GetUserIdAsync(string userToken, CancellationToken ct) => facebook.GetUserIdAsync(userToken, ct);

    public async Task<NetworkOutcome<IReadOnlyList<InstagramAccountInfo>>> ListAccountsAsync(string userToken, CancellationToken ct)
    {
        var o = options.Value.Facebook;
        NetworkReply reply;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"{o.GraphBaseUrl.TrimEnd('/')}/{o.ApiVersion.Trim('/')}/me/accounts?fields=id,name,access_token,instagram_business_account%7Bid,username%7D&limit=100");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", userToken);
            reply = await NetworkHttp.SendAsync(clients.CreateClient(FacebookNetwork.ClientName), request, ct);
        }
        catch (NetworkDown)
        {
            return NetworkOutcome<IReadOnlyList<InstagramAccountInfo>>.Fail(NetworkErrorKind.Unavailable, "Meta could not be reached. Try again later.");
        }
        if (!reply.IsSuccess || reply.Json is null) return GraphErrors.Fail<IReadOnlyList<InstagramAccountInfo>>(reply, userToken, o.AppSecret, log);

        var found = new List<InstagramAccountInfo>();
        if (reply.Json.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            foreach (var page in data.EnumerateArray())
            {
                var ig = NetworkHttp.Child(page, "instagram_business_account");
                if (NetworkHttp.String(ig, "id") is { } igId && NetworkHttp.String(page, "id") is { } pageId && NetworkHttp.String(page, "access_token") is { } token)
                    found.Add(new InstagramAccountInfo(igId, NetworkHttp.String(ig, "username") ?? igId, pageId, NetworkHttp.String(page, "name") ?? pageId, token));
            }
        return NetworkOutcome<IReadOnlyList<InstagramAccountInfo>>.Success(found);
    }
}
