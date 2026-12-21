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
/// The only code that talks to TikTok's Content Posting API: refresh token → access token (a new refresh token goes to <see cref="CredentialRotation"/>), then the
/// direct post of a video: <c>init</c> (size and chunks), chunked <c>PUT</c>s to the upload address, then looks at the publish status. The upload is not resumed after a
/// failure: the next try starts it again. Unaudited clients post privately only. Addresses, fields, chunk rules and status names are from documentation and unverified.
/// </summary>
public sealed class TikTokClient(IHttpClientFactory clients, IOptions<SocialOptions> options, CredentialRotation rotation, ILogger<TikTokClient> log, IAppCredentials apps) : ITikTokClient
{
    private const long MiB = 1024 * 1024;
    private string? _secret;

    public async Task<NetworkOutcome<TikTokUser>> GetUserAsync(string refreshToken, CancellationToken ct)
    {
        var access = await AccessTokenAsync(refreshToken, ct);
        if (!access.Ok) return Re<TikTokUser>(access.Error!);
        var call = await SendAsync(access.Value!, HttpMethod.Get, "user/info/?fields=open_id,display_name", null, refreshToken, ct);
        if (!call.Ok) return Re<TikTokUser>(call.Error!);
        var user = NetworkHttp.Child(NetworkHttp.Child(call.Value, "data"), "user");
        var id = NetworkHttp.String(user, "open_id");
        return id is null
            ? NetworkOutcome<TikTokUser>.Fail(NetworkErrorKind.Unavailable, "TikTok answered without the account.")
            : NetworkOutcome<TikTokUser>.Success(new TikTokUser(id, NetworkHttp.String(user, "display_name") ?? id));
    }

    public async Task<NetworkOutcome<TikTokPosted>> PostVideoAsync(TikTokPost post, CancellationToken ct)
    {
        var o = options.Value.TikTok;
        var access = await AccessTokenAsync(post.RefreshToken, ct);
        if (!access.Ok) return Re<TikTokPosted>(access.Error!);
        var token = access.Value!;

        var probe = await post.OpenAt(0, ct);
        if (!probe.Ok) return Re<TikTokPosted>(probe.Error!);
        var total = probe.Value!.Length;
        var type = string.IsNullOrWhiteSpace(probe.Value.ContentType) ? "video/mp4" : probe.Value.ContentType;
        await probe.Value.DisposeAsync();
        if (total <= 0) return NetworkOutcome<TikTokPosted>.Fail(NetworkErrorKind.Rejected, "The video file is empty.");
        if (total > o.MaxVideoMegabytes * MiB) return NetworkOutcome<TikTokPosted>.Fail(NetworkErrorKind.Rejected, $"The video is bigger than {o.MaxVideoMegabytes} MB.");

        // A video that fits in one chunk goes whole; a bigger one in chunks of the configured size, the last chunk taking the remainder.
        var chunk = Math.Clamp(o.ChunkMegabytes, 5, 64) * MiB;
        var single = total <= chunk;
        var chunkSize = single ? total : chunk;
        var count = single ? 1 : (int)(total / chunk);

        // An unaudited client may only post privately: ask for what will happen, so the answer is honest.
        var forced = !post.Private && !o.Audited;
        var privacy = post.Private || !o.Audited ? "SELF_ONLY" : "PUBLIC_TO_EVERYONE";
        var init = JsonSerializer.Serialize(new
        {
            post_info = new { title = post.Caption, privacy_level = privacy, disable_duet = false, disable_comment = false, disable_stitch = false },
            source_info = new { source = "FILE_UPLOAD", video_size = total, chunk_size = chunkSize, total_chunk_count = count }
        });
        var started = await SendAsync(token, HttpMethod.Post, "post/publish/video/init/", new StringContent(init, Encoding.UTF8, "application/json"), post.RefreshToken, ct);
        if (!started.Ok) return Re<TikTokPosted>(started.Error!);
        var data = NetworkHttp.Child(started.Value, "data");
        var publishId = NetworkHttp.String(data, "publish_id");
        var uploadUrl = NetworkHttp.String(data, "upload_url");
        if (publishId is null || uploadUrl is null || !Uri.TryCreate(uploadUrl, UriKind.Absolute, out var upload) || upload.Scheme != Uri.UriSchemeHttps)
            return NetworkOutcome<TikTokPosted>.Fail(NetworkErrorKind.Unavailable, "TikTok did not return an upload address.");

        var file = await post.OpenAt(0, ct);
        if (!file.Ok) return Re<TikTokPosted>(file.Error!);
        await using (var video = file.Value!)
        {
            long offset = 0;
            for (var i = 0; i < count; i++)
            {
                var size = (int)(i == count - 1 ? total - offset : chunkSize);
                var buffer = new byte[size];
                var read = 0;
                while (read < size)
                {
                    var n = await video.Content.ReadAsync(buffer.AsMemory(read, size - read), ct);
                    if (n == 0) break;
                    read += n;
                }
                if (read < size) return NetworkOutcome<TikTokPosted>.Fail(NetworkErrorKind.Unavailable, "The video file ended before its size. Try again.");

                NetworkReply sent;
                try
                {
                    using var put = new HttpRequestMessage(HttpMethod.Put, upload) { Content = new ByteArrayContent(buffer) };
                    put.Content.Headers.ContentType = new MediaTypeHeaderValue(type);
                    put.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + size - 1, total);
                    sent = await NetworkHttp.SendAsync(clients.CreateClient(TikTokNetwork.ClientName), put, ct);
                }
                catch (NetworkDown) { return NetworkOutcome<TikTokPosted>.Fail(NetworkErrorKind.Unavailable, "TikTok could not be reached. Try again later."); }
                if (!sent.IsSuccess)
                {
                    log.LogWarning("TikTok chunk upload failed with {Status}", sent.Status);
                    return NetworkOutcome<TikTokPosted>.Fail(sent.Status >= 500 || sent.Status == 429 ? NetworkErrorKind.Unavailable : NetworkErrorKind.Rejected, "TikTok did not take the video upload.");
                }
                offset += size;
                if (post.Progress is { } progress) await progress(offset, ct);
            }
        }

        for (var look = 0; look < Math.Max(1, o.StatusPollAttempts); look++)
        {
            var asked = await SendAsync(token, HttpMethod.Post, "post/publish/status/fetch/", new StringContent(JsonSerializer.Serialize(new { publish_id = publishId }), Encoding.UTF8, "application/json"), post.RefreshToken, ct);
            if (!asked.Ok) return Re<TikTokPosted>(asked.Error!);
            var status = NetworkHttp.String(NetworkHttp.Child(asked.Value, "data"), "status");
            if (status == "PUBLISH_COMPLETE")
            {
                var ids = NetworkHttp.Child(NetworkHttp.Child(asked.Value, "data"), "publicaly_available_post_id"); // (sic) the API's own spelling
                string? postId = ids is { ValueKind: JsonValueKind.Array } a && a.GetArrayLength() > 0 ? a[0].ToString() : null;
                return NetworkOutcome<TikTokPosted>.Success(new TikTokPosted(publishId, postId, null, forced));
            }
            if (status == "FAILED")
                return NetworkOutcome<TikTokPosted>.Fail(NetworkErrorKind.Rejected, "TikTok could not publish the video" + (NetworkHttp.String(NetworkHttp.Child(asked.Value, "data"), "fail_reason") is { Length: > 0 } why ? ": " + Redact.Secrets(why, token) : "."));
            if (o.StatusPollSeconds > 0) await Task.Delay(TimeSpan.FromSeconds(o.StatusPollSeconds), ct);
        }
        // Not known to have failed, so a repeat may post it twice: this is a wait, and the message says to check the account first.
        return NetworkOutcome<TikTokPosted>.Fail(NetworkErrorKind.Unavailable, "TikTok is still processing the video. Check the account before trying again.");
    }

    private static NetworkOutcome<T> Re<T>(NetworkError e) => NetworkOutcome<T>.Fail(e.Kind, e.Message, e.RetryAfter);

    private async Task<NetworkOutcome<string>> AccessTokenAsync(string refreshToken, CancellationToken ct)
    {
        var o = options.Value.TikTok;
        if (await apps.ResolveAsync(SocialNetworkKeys.TikTok, ct) is not { } app) return NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, NetworkHttp.NoApp);
        _secret = app.ClientSecret;
        NetworkReply reply;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, o.TokenUrl)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_key"] = app.ClientId, ["client_secret"] = app.ClientSecret, ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken
                })
            };
            reply = await NetworkHttp.SendAsync(clients.CreateClient(TikTokNetwork.ClientName), request, ct);
        }
        catch (NetworkDown) { return NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "TikTok could not be reached. Try again later."); }
        if (reply.Status >= 500) return NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "TikTok had a problem. Try again later.");
        if (reply.Status == 429) return NetworkOutcome<string>.Fail(NetworkErrorKind.RateLimited, "TikTok asks to slow down. Try again later.", reply.RetryAfter ?? TimeSpan.FromMinutes(15));
        var access = reply.Json is null ? null : NetworkHttp.String(reply.Json.RootElement, "access_token");
        if (reply.IsSuccess && access is not null)
        {
            if (NetworkHttp.String(reply.Json!.RootElement, "refresh_token") is { Length: > 0 } next && next != refreshToken) rotation.Set(next); // TikTok may replace it
            return NetworkOutcome<string>.Success(access);
        }
        log.LogWarning("TikTok token refresh failed with {Status}", reply.Status);
        return NetworkOutcome<string>.Fail(NetworkErrorKind.Token, "TikTok refused the account's access (it was revoked or expired). Connect the account again.");
    }

    private async Task<NetworkOutcome<JsonElement>> SendAsync(string accessToken, HttpMethod method, string path, HttpContent? content, string? refreshToken, CancellationToken ct)
    {
        var o = options.Value.TikTok;
        NetworkReply reply;
        try
        {
            using var request = new HttpRequestMessage(method, $"{o.ApiBaseUrl.TrimEnd('/')}/{path}") { Content = content };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            reply = await NetworkHttp.SendAsync(clients.CreateClient(TikTokNetwork.ClientName), request, ct);
        }
        catch (NetworkDown) { return NetworkOutcome<JsonElement>.Fail(NetworkErrorKind.Unavailable, "TikTok could not be reached. Try again later."); }

        // TikTok answers 200 with an error object ({"error":{"code":"ok"}} on success).
        var error = NetworkHttp.Child(reply.Json?.RootElement, "error");
        var code = NetworkHttp.String(error, "code");
        if (reply.IsSuccess && reply.Json is not null && (code is null || code == "ok")) return NetworkOutcome<JsonElement>.Success(reply.Json.RootElement);

        var detail = Redact.Secrets(NetworkHttp.String(error, "message"), accessToken, refreshToken, _secret ?? o.ClientSecret);
        log.LogWarning("TikTok error {Status} {Code}", reply.Status, code);
        if (reply.Status >= 500) return NetworkOutcome<JsonElement>.Fail(NetworkErrorKind.Unavailable, "TikTok had a problem. Try again later.");
        if (reply.Status == 429 || code is "rate_limit_exceeded" or "spam_risk_too_many_posts")
            return NetworkOutcome<JsonElement>.Fail(NetworkErrorKind.RateLimited, "TikTok asks to slow down. Try again later.", reply.RetryAfter ?? TimeSpan.FromHours(1));
        if (reply.Status == 401 || code is "access_token_invalid") return NetworkOutcome<JsonElement>.Fail(NetworkErrorKind.Token, "TikTok refused the account's access. Connect the account again.");
        if (code == "unaudited_client_can_only_post_to_private_accounts")
            return NetworkOutcome<JsonElement>.Fail(NetworkErrorKind.Rejected, "TikTok has not audited this app: it can only post to private accounts until the audit is done.");
        return NetworkOutcome<JsonElement>.Fail(NetworkErrorKind.Rejected, string.IsNullOrWhiteSpace(detail) ? "TikTok refused the request." : "TikTok refused it: " + detail);
    }
}
