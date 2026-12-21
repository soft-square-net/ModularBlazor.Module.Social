using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>
/// The only code that talks to LinkedIn's API. A call gets a short-lived access token from the refresh token first (the new refresh token LinkedIn may return
/// is handed to <see cref="CredentialRotation"/>); tokens travel in headers, failure messages are cleaned. The endpoints, the version header and the
/// fields are from documentation and unverified.
/// </summary>
public sealed class LinkedInClient(IHttpClientFactory clients, IOptions<SocialOptions> options, CredentialRotation rotation, ILogger<LinkedInClient> log, IAppCredentials apps) : ILinkedInClient
{
    private string? _secret;

    public async Task<NetworkOutcome<IReadOnlyList<LinkedInOrganization>>> ListOrganizationsAsync(string refreshToken, CancellationToken ct)
    {
        var access = await AccessTokenAsync(refreshToken, ct);
        if (!access.Ok) return Re<IReadOnlyList<LinkedInOrganization>>(access.Error!);
        var acl = await SendAsync(access.Value!, HttpMethod.Get, "organizationAcls?q=roleAssignee&role=ADMINISTRATOR&state=APPROVED", null, refreshToken, ct);
        if (!acl.Ok) return Re<IReadOnlyList<LinkedInOrganization>>(acl.Error!);
        var list = new List<LinkedInOrganization>();
        if (acl.Value!.Json!.RootElement.TryGetProperty("elements", out var elements) && elements.ValueKind == JsonValueKind.Array)
            foreach (var e in elements.EnumerateArray())
            {
                var id = OrganizationId(NetworkHttp.String(e, "organization"));
                if (id is null || list.Any(o => o.Id == id)) continue;
                var named = await SendAsync(access.Value!, HttpMethod.Get, "organizations/" + id, null, refreshToken, ct);
                var name = named.Ok ? NetworkHttp.String(named.Value!.Json!.RootElement, "localizedName") : null;
                list.Add(new LinkedInOrganization(id, string.IsNullOrWhiteSpace(name) ? "Organization " + id : name));
            }
        return NetworkOutcome<IReadOnlyList<LinkedInOrganization>>.Success(list);
    }

    public async Task<NetworkOutcome<string>> PostAsync(string refreshToken, string organizationId, string text, string linkUrl, string title, CancellationToken ct)
    {
        if (!organizationId.All(char.IsAsciiDigit) || organizationId.Length is 0 or > 20) return NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, "That is not a LinkedIn organization id.");
        var access = await AccessTokenAsync(refreshToken, ct);
        if (!access.Ok) return Re<string>(access.Error!);
        var body = JsonSerializer.Serialize(new
        {
            author = "urn:li:organization:" + organizationId,
            commentary = text,
            visibility = "PUBLIC",
            distribution = new { feedDistribution = "MAIN_FEED", targetEntities = Array.Empty<string>(), thirdPartyDistributionChannels = Array.Empty<string>() },
            content = new { article = new { source = linkUrl, title } },
            lifecycleState = "PUBLISHED",
            isReshareDisabledByAuthor = false
        });
        var sent = await SendAsync(access.Value!, HttpMethod.Post, "posts", new StringContent(body, Encoding.UTF8, "application/json"), refreshToken, ct);
        if (!sent.Ok) return Re<string>(sent.Error!);
        var urn = sent.Value!.ResourceId;
        return IsPostUrn(urn) ? NetworkOutcome<string>.Success(urn!) : NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "LinkedIn answered without the post's id.");
    }

    public async Task<NetworkOutcome<bool>> DeleteAsync(string refreshToken, string postUrn, CancellationToken ct)
    {
        if (!IsPostUrn(postUrn)) return NetworkOutcome<bool>.Fail(NetworkErrorKind.Rejected, "That is not a LinkedIn post id.");
        var access = await AccessTokenAsync(refreshToken, ct);
        if (!access.Ok) return Re<bool>(access.Error!);
        var sent = await SendAsync(access.Value!, HttpMethod.Delete, "posts/" + Uri.EscapeDataString(postUrn), null, refreshToken, ct);
        return sent.Ok ? NetworkOutcome<bool>.Success(true) : Re<bool>(sent.Error!);
    }

    private static NetworkOutcome<T> Re<T>(NetworkError e) => NetworkOutcome<T>.Fail(e.Kind, e.Message, e.RetryAfter);

    /// <summary>"urn:li:organization:123" → "123".</summary>
    private static string? OrganizationId(string? urn) =>
        urn is not null && urn.StartsWith("urn:li:organization:", StringComparison.Ordinal) && urn[20..] is { Length: > 0 and <= 20 } id && id.All(char.IsAsciiDigit) ? id : null;

    /// <summary>A post's URN: <c>urn:li:share:…</c> or <c>urn:li:ugcPost:…</c> and digits.</summary>
    public static bool IsPostUrn(string? urn)
    {
        if (urn is null) return false;
        foreach (var prefix in new[] { "urn:li:share:", "urn:li:ugcPost:" })
            if (urn.StartsWith(prefix, StringComparison.Ordinal)) return urn[prefix.Length..] is { Length: > 0 and <= 25 } id && id.All(char.IsAsciiDigit);
        return false;
    }

    private async Task<NetworkOutcome<string>> AccessTokenAsync(string refreshToken, CancellationToken ct)
    {
        var o = options.Value.LinkedIn;
        if (await apps.ResolveAsync(SocialNetworkKeys.LinkedIn, ct) is not { } app) return NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, NetworkHttp.NoApp);
        _secret = app.ClientSecret;
        NetworkReply reply;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, o.TokenUrl)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken, ["client_id"] = app.ClientId, ["client_secret"] = app.ClientSecret
                })
            };
            reply = await NetworkHttp.SendAsync(clients.CreateClient(LinkedInNetwork.ClientName), request, ct);
        }
        catch (NetworkDown) { return NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "LinkedIn could not be reached. Try again later."); }
        if (reply.Status >= 500) return NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "LinkedIn had a problem. Try again later.");
        if (reply.Status == 429) return NetworkOutcome<string>.Fail(NetworkErrorKind.RateLimited, "LinkedIn asks to slow down. Try again later.", reply.RetryAfter ?? TimeSpan.FromMinutes(15));
        var access = reply.Json is null ? null : NetworkHttp.String(reply.Json.RootElement, "access_token");
        if (reply.IsSuccess && access is not null)
        {
            if (NetworkHttp.String(reply.Json!.RootElement, "refresh_token") is { Length: > 0 } next && next != refreshToken) rotation.Set(next);
            return NetworkOutcome<string>.Success(access);
        }
        log.LogWarning("LinkedIn token refresh failed with {Status}", reply.Status);
        return NetworkOutcome<string>.Fail(NetworkErrorKind.Token, "LinkedIn refused the account's access (it was revoked or the refresh token expired). Connect the account again.");
    }

    private async Task<NetworkOutcome<NetworkResult>> SendAsync(string accessToken, HttpMethod method, string path, HttpContent? content, string? refreshToken, CancellationToken ct)
    {
        var o = options.Value.LinkedIn;
        NetworkReply reply;
        try
        {
            using var request = new HttpRequestMessage(method, $"{o.ApiBaseUrl.TrimEnd('/')}/{path}") { Content = content };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            request.Headers.TryAddWithoutValidation("LinkedIn-Version", o.ApiVersion);
            request.Headers.TryAddWithoutValidation("X-Restli-Protocol-Version", "2.0.0");
            reply = await NetworkHttp.SendAsync(clients.CreateClient(LinkedInNetwork.ClientName), request, ct);
        }
        catch (NetworkDown) { return NetworkOutcome<NetworkResult>.Fail(NetworkErrorKind.Unavailable, "LinkedIn could not be reached. Try again later."); }

        if (reply.IsSuccess) return NetworkOutcome<NetworkResult>.Success(new NetworkResult(reply.Json, reply.ResourceId));
        var detail = Redact.Secrets(NetworkHttp.String(reply.Json?.RootElement, "message"), accessToken, refreshToken, _secret ?? o.ClientSecret);
        log.LogWarning("LinkedIn error {Status}", reply.Status);
        if (reply.Status >= 500) return NetworkOutcome<NetworkResult>.Fail(NetworkErrorKind.Unavailable, "LinkedIn had a problem. Try again later.");
        if (reply.Status == 429) return NetworkOutcome<NetworkResult>.Fail(NetworkErrorKind.RateLimited, "LinkedIn asks to slow down. Try again later.", reply.RetryAfter ?? TimeSpan.FromHours(1));
        if (reply.Status == 401) return NetworkOutcome<NetworkResult>.Fail(NetworkErrorKind.Token, "LinkedIn refused the account's access. Connect the account again.");
        if (reply.Status == 403) return NetworkOutcome<NetworkResult>.Fail(NetworkErrorKind.Rejected, "LinkedIn says this app or member may not do that (the app's Community Management API access, or the member's role on the Page)." + (string.IsNullOrWhiteSpace(detail) ? "" : " " + detail));
        return NetworkOutcome<NetworkResult>.Fail(NetworkErrorKind.Rejected, string.IsNullOrWhiteSpace(detail) ? "LinkedIn refused the request." : "LinkedIn refused it: " + detail);
    }
}

/// <summary>What a LinkedIn call returned: the JSON body (an empty object when there was none) and the new resource's id from the <c>x-restli-id</c> header.</summary>
internal sealed record NetworkResult(JsonDocument? JsonOrNull, string? ResourceId)
{
    public JsonDocument Json => JsonOrNull ?? JsonDocument.Parse("{}");
}
