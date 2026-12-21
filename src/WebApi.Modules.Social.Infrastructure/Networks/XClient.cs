using soft.square.net.WebApi.Modules.Social.Core;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>
/// X's API v2 over HTTP (written from X's documentation, <b>never run against X</b>). Every call turns the refresh token into a short-lived access token
/// first; X returns a <em>new</em> refresh token each time and the old one stops working, so the new one is handed to <see cref="CredentialRotation"/> at once
/// and the caller saves it. Tokens go in the Authorization header only; failure messages are cleaned of them.
/// </summary>
public sealed class XClient(IHttpClientFactory clients, IOptions<SocialOptions> options, CredentialRotation rotation, ILogger<XClient> log, IAppCredentials? apps = null) : IXClient
{
    private string? _secret; // the secret of the app in use, only to clean it out of messages
    public async Task<NetworkOutcome<XUser>> GetMeAsync(string refreshToken, CancellationToken ct)
    {
        var call = await CallAsync(refreshToken, HttpMethod.Get, "users/me", null, ct);
        if (!call.Ok) return Re<XUser>(call.Error!);
        var data = NetworkHttp.Child(call.Value!.RootElement, "data");
        var id = NetworkHttp.String(data, "id");
        var username = NetworkHttp.String(data, "username");
        return id is null || username is null
            ? NetworkOutcome<XUser>.Fail(NetworkErrorKind.Unavailable, "X answered without the account.")
            : NetworkOutcome<XUser>.Success(new XUser(id, username, NetworkHttp.String(data, "name")));
    }

    public async Task<NetworkOutcome<string>> PostAsync(XPost post, CancellationToken ct)
    {
        var access = await AccessTokenAsync(post.RefreshToken, ct);
        if (!access.Ok) return Re<string>(access.Error!);

        string? mediaId = null;
        if (post.Image is not null)
        {
            var opened = await post.Image(ct);
            if (!opened.Ok) return Re<string>(opened.Error!);
            await using var file = opened.Value!;
            var uploaded = await UploadImageAsync(access.Value!, file, ct);
            if (uploaded is { Ok: false }) return Re<string>(uploaded.Error!);
            mediaId = uploaded?.Value;
            if (mediaId is null) return NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, "X did not take the image.");
        }

        var body = mediaId is null
            ? JsonSerializer.Serialize(new { text = post.Text })
            : JsonSerializer.Serialize(new { text = post.Text, media = new { media_ids = new[] { mediaId } } });
        var sent = await SendAsync(access.Value!, HttpMethod.Post, "tweets", new StringContent(body, Encoding.UTF8, "application/json"), post.RefreshToken, ct);
        if (!sent.Ok) return Re<string>(sent.Error!);
        var id = NetworkHttp.String(NetworkHttp.Child(sent.Value!.RootElement, "data"), "id");
        return id is null ? NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "X answered without the post's id.") : NetworkOutcome<string>.Success(id);
    }

    public async Task<NetworkOutcome<bool>> DeleteAsync(string refreshToken, string postId, CancellationToken ct)
    {
        if (!IsId(postId)) return NetworkOutcome<bool>.Fail(NetworkErrorKind.Rejected, "That is not an X post id.");
        var call = await CallAsync(refreshToken, HttpMethod.Delete, "tweets/" + postId, null, ct);
        if (!call.Ok) return Re<bool>(call.Error!);
        return NetworkHttp.Child(NetworkHttp.Child(call.Value!.RootElement, "data"), "deleted") is { ValueKind: JsonValueKind.True }
            ? NetworkOutcome<bool>.Success(true)
            : NetworkOutcome<bool>.Fail(NetworkErrorKind.Rejected, "X did not delete the post.");
    }

    public async Task<NetworkOutcome<PostStats>> GetStatsAsync(string refreshToken, string postId, CancellationToken ct)
    {
        if (!IsId(postId)) return NetworkOutcome<PostStats>.Fail(NetworkErrorKind.Rejected, "That is not an X post id.");
        var call = await CallAsync(refreshToken, HttpMethod.Get, "tweets/" + postId + "?tweet.fields=public_metrics", null, ct);
        if (!call.Ok) return Re<PostStats>(call.Error!);
        var m = NetworkHttp.Child(NetworkHttp.Child(call.Value!.RootElement, "data"), "public_metrics");
        if (m is null) return NetworkOutcome<PostStats>.Fail(NetworkErrorKind.Rejected, "X has no such post (deleted, or not visible to this account).");
        long? Get(string n) => m.Value.TryGetProperty(n, out var v) && v.TryGetInt64(out var x) ? x : null;
        long? shares = Get("retweet_count") is { } r ? r + (Get("quote_count") ?? 0) : null;
        return NetworkOutcome<PostStats>.Success(new PostStats(Get("impression_count"), Get("like_count"), shares, Get("reply_count")));
    }

    private static NetworkOutcome<T> Re<T>(NetworkError e) => NetworkOutcome<T>.Fail(e.Kind, e.Message, e.RetryAfter);

    /// <summary>Post ids are digits.</summary>
    private static bool IsId(string id) => id.Length is > 0 and <= 25 && id.All(char.IsAsciiDigit);

    private async Task<NetworkOutcome<JsonDocument>> CallAsync(string refreshToken, HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        var access = await AccessTokenAsync(refreshToken, ct);
        return access.Ok ? await SendAsync(access.Value!, method, path, content, refreshToken, ct) : Re<JsonDocument>(access.Error!);
    }

    private async Task<NetworkOutcome<string>?> UploadImageAsync(string accessToken, VideoFile file, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        var bytes = new ByteArrayContent(await ReadAllAsync(file.Content, ct));
        bytes.Headers.ContentType = new MediaTypeHeaderValue(string.IsNullOrWhiteSpace(file.ContentType) ? "image/jpeg" : file.ContentType);
        form.Add(bytes, "media", "image");
        form.Add(new StringContent("tweet_image"), "media_category");
        var sent = await SendAsync(accessToken, HttpMethod.Post, "media/upload", form, null, ct);
        if (!sent.Ok) return Re<string>(sent.Error!);
        var id = NetworkHttp.String(NetworkHttp.Child(sent.Value!.RootElement, "data"), "id") ?? NetworkHttp.String(sent.Value.RootElement, "media_id_string");
        return id is null ? null : NetworkOutcome<string>.Success(id);
    }

    private static async Task<byte[]> ReadAllAsync(Stream s, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        await s.CopyToAsync(ms, ct);
        return ms.ToArray();
    }

    /// <summary>The refresh_token grant. <c>invalid_grant</c> (revoked, or already used: X's token is single use) means connect again.</summary>
    private async Task<NetworkOutcome<string>> AccessTokenAsync(string refreshToken, CancellationToken ct)
    {
        var o = options.Value.X;
        var app = await NetworkHttp.AppAsync(apps, options.Value, SocialNetworkKeys.X, ct);
        if (app is null) return NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, NetworkHttp.NoApp);
        _secret = app.ClientSecret;
        NetworkReply reply;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, o.TokenUrl)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken, ["client_id"] = app.ClientId })
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(app.ClientId + ":" + app.ClientSecret)));
            reply = await NetworkHttp.SendAsync(clients.CreateClient(XNetwork.ClientName), request, ct);
        }
        catch (NetworkDown)
        {
            return NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "X could not be reached. Try again later.");
        }
        if (reply.Status >= 500) return NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "X had a problem. Try again later.");
        if (reply.Status == 429) return NetworkOutcome<string>.Fail(NetworkErrorKind.RateLimited, "X asks to slow down. Try again later.", reply.RetryAfter ?? TimeSpan.FromMinutes(15));
        var access = reply.Json is null ? null : NetworkHttp.String(reply.Json.RootElement, "access_token");
        if (reply.IsSuccess && access is not null)
        {
            // The old refresh token is dead from here on: whoever called must save this one, even if the rest of the call fails.
            if (NetworkHttp.String(reply.Json!.RootElement, "refresh_token") is { Length: > 0 } next && next != refreshToken) rotation.Set(next);
            return NetworkOutcome<string>.Success(access);
        }
        log.LogWarning("X token refresh failed with {Status}", reply.Status);
        return NetworkOutcome<string>.Fail(NetworkErrorKind.Token, "X refused the account's access (it was revoked, or the token was already used). Connect the account again.");
    }

    private async Task<NetworkOutcome<JsonDocument>> SendAsync(string accessToken, HttpMethod method, string path, HttpContent? content, string? refreshToken, CancellationToken ct)
    {
        var o = options.Value.X;
        NetworkReply reply;
        try
        {
            using var request = new HttpRequestMessage(method, $"{o.ApiBaseUrl.TrimEnd('/')}/{path}") { Content = content };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            reply = await NetworkHttp.SendAsync(clients.CreateClient(XNetwork.ClientName), request, ct);
        }
        catch (NetworkDown)
        {
            return NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.Unavailable, "X could not be reached. Try again later.");
        }
        if (reply.IsSuccess && reply.Json is not null && NetworkHttp.Child(reply.Json.RootElement, "errors") is null) return NetworkOutcome<JsonDocument>.Success(reply.Json);

        var root = reply.Json?.RootElement;
        var detail = Redact.Secrets(NetworkHttp.String(root, "detail") ?? NetworkHttp.String(root, "title"), accessToken, refreshToken, _secret ?? o.ClientSecret);
        log.LogWarning("X error {Status}", reply.Status);
        if (reply.Status >= 500) return NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.Unavailable, "X had a problem. Try again later.");
        if (reply.Status == 429) return NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.RateLimited, "X asks to slow down. Try again later.", reply.RetryAfter ?? TimeSpan.FromMinutes(15));
        if (reply.Status == 401) return NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.Token, "X refused the account's access. Connect the account again.");
        if (reply.Status == 402) return NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.RateLimited, "X says the API credit of this platform's developer account is used up. Add credit; the post is tried again later.", TimeSpan.FromHours(6));
        return NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.Rejected, string.IsNullOrWhiteSpace(detail) ? "X refused the request." : "X refused it: " + detail);
    }
}
