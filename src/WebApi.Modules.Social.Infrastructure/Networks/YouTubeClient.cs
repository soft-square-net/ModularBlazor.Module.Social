using soft.square.net.WebApi.Modules.Social.Core;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>
/// YouTube Data API v3 over HTTP: the only code that talks to Google about videos. A refresh token is exchanged for a short-lived
/// access token for each call (never stored); the access token goes in the <c>Authorization</c> header, never in an address; the
/// upload session address (a capability) and every token are kept out of logs and messages. The upload is the resumable protocol:
/// start a session, send chunks with <c>Content-Range</c>, ask <c>bytes */total</c> to find where to continue. Written from Google's
/// documentation and not run against Google (no real account was used): see the README.
/// </summary>
public sealed class YouTubeClient(IHttpClientFactory clients, IOptions<SocialOptions> options, ILogger<YouTubeClient> log, IAppCredentials? apps = null) : IYouTubeClient
{
    private string? _secret;
    private const int ChunkUnit = 256 * 1024; // YouTube wants chunks in multiples of 256 KiB (but the last)

    private readonly record struct Raw(int Status, HttpResponseHeaders Headers, JsonDocument? Json, TimeSpan? RetryAfter);

    public async Task<NetworkOutcome<YouTubeChannel>> GetChannelAsync(string refreshToken, CancellationToken ct)
    {
        var access = await AccessTokenAsync(refreshToken, ct);
        if (!access.Ok) return NetworkOutcome<YouTubeChannel>.Fail(access.Error!.Kind, access.Error.Message, access.Error.RetryAfter);
        var o = options.Value.YouTube;
        var call = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, $"{o.ApiBaseUrl.TrimEnd('/')}/channels?part=snippet&mine=true"), access.Value!, ct);
        if (!call.Ok) return NetworkOutcome<YouTubeChannel>.Fail(call.Error!.Kind, call.Error.Message, call.Error.RetryAfter);
        var failed = Failure(call.Value, refreshToken, access.Value!);
        if (failed is not null) return failed.As<YouTubeChannel>();

        var items = call.Value.Json!.RootElement.TryGetProperty("items", out var list) && list.ValueKind == JsonValueKind.Array ? list : default;
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() == 0)
            return NetworkOutcome<YouTubeChannel>.Fail(NetworkErrorKind.Rejected, "That Google account has no YouTube channel. Create one in YouTube first.");
        var channel = items[0];
        var id = NetworkHttp.String(channel, "id");
        if (id is null) return NetworkOutcome<YouTubeChannel>.Fail(NetworkErrorKind.Unavailable, "YouTube answered without the channel's id.");
        return NetworkOutcome<YouTubeChannel>.Success(new YouTubeChannel(id, NetworkHttp.String(NetworkHttp.Child(channel, "snippet"), "title") ?? id));
    }

    public async Task<NetworkOutcome<bool>> DeleteAsync(string refreshToken, string videoId, CancellationToken ct)
    {
        if (!YouTubeEmbed.IsVideoId(videoId)) return NetworkOutcome<bool>.Fail(NetworkErrorKind.Rejected, "That is not a YouTube video id.");
        var access = await AccessTokenAsync(refreshToken, ct);
        if (!access.Ok) return NetworkOutcome<bool>.Fail(access.Error!.Kind, access.Error.Message, access.Error.RetryAfter);
        var o = options.Value.YouTube;
        var call = await SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, $"{o.ApiBaseUrl.TrimEnd('/')}/videos?id={Uri.EscapeDataString(videoId)}"), access.Value!, ct);
        if (!call.Ok) return NetworkOutcome<bool>.Fail(call.Error!.Kind, call.Error.Message, call.Error.RetryAfter);
        if (call.Value.Status == 204) return NetworkOutcome<bool>.Success(true);
        return (Failure(call.Value, refreshToken, access.Value!) ?? NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.Rejected, "YouTube did not delete the video.")).As<bool>();
    }

    public async Task<NetworkOutcome<PostStats>> GetStatsAsync(string refreshToken, string videoId, CancellationToken ct)
    {
        if (!YouTubeEmbed.IsVideoId(videoId)) return NetworkOutcome<PostStats>.Fail(NetworkErrorKind.Rejected, "That is not a YouTube video id.");
        var access = await AccessTokenAsync(refreshToken, ct);
        if (!access.Ok) return access.As<PostStats, string>();
        var o = options.Value.YouTube;
        var call = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, $"{o.ApiBaseUrl.TrimEnd('/')}/videos?part=statistics&id={Uri.EscapeDataString(videoId)}"), access.Value!, ct);
        if (!call.Ok) return call.As<PostStats, Raw>();
        var failed = Failure(call.Value, refreshToken, access.Value!);
        if (failed is not null) return failed.As<PostStats>();
        var items = call.Value.Json?.RootElement.TryGetProperty("items", out var list) == true && list.ValueKind == JsonValueKind.Array ? list : default;
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() == 0)
            return NetworkOutcome<PostStats>.Fail(NetworkErrorKind.Rejected, "YouTube has no such video (deleted, or private to another account).");
        var stats = NetworkHttp.Child(items[0], "statistics");
        // YouTube sends the counts as strings and leaves out the ones the owner hides; it has no share count.
        return NetworkOutcome<PostStats>.Success(new PostStats(Count(stats, "viewCount"), Count(stats, "likeCount"), null, Count(stats, "commentCount")));
    }

    public async Task<NetworkOutcome<CommentBatch>> ListCommentsAsync(string refreshToken, string videoId, string? cursor, int max, CancellationToken ct)
    {
        if (!YouTubeEmbed.IsVideoId(videoId)) return NetworkOutcome<CommentBatch>.Fail(NetworkErrorKind.Rejected, "That is not a YouTube video id.");
        var access = await AccessTokenAsync(refreshToken, ct);
        if (!access.Ok) return access.As<CommentBatch, string>();
        var o = options.Value.YouTube;
        var url = $"{o.ApiBaseUrl.TrimEnd('/')}/commentThreads?part=snippet&order=time&textFormat=plainText&maxResults={Math.Clamp(max, 1, 100)}&videoId={Uri.EscapeDataString(videoId)}"
                  + (cursor is { Length: > 0 } ? "&pageToken=" + Uri.EscapeDataString(cursor) : "");
        var call = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url), access.Value!, ct);
        if (!call.Ok) return call.As<CommentBatch, Raw>();
        var failed = Failure(call.Value, refreshToken, access.Value!);
        if (failed is not null) return failed.As<CommentBatch>();
        var root = call.Value.Json!.RootElement;
        var comments = new List<NetworkComment>();
        if (root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            foreach (var thread in items.EnumerateArray())
            {
                var top = NetworkHttp.Child(NetworkHttp.Child(NetworkHttp.Child(thread, "snippet"), "topLevelComment"), "snippet");
                var id = NetworkHttp.String(NetworkHttp.Child(NetworkHttp.Child(thread, "snippet"), "topLevelComment"), "id") ?? NetworkHttp.String(thread, "id");
                var text = NetworkHttp.String(top, "textDisplay");
                if (id is null || text is null) continue;
                // Only the display name is read: the author's channel id, picture and url in the answer are ignored.
                var when = DateTimeOffset.TryParse(NetworkHttp.String(top, "publishedAt"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : DateTimeOffset.UtcNow;
                comments.Add(new NetworkComment(id, NetworkHttp.String(top, "authorDisplayName"), text, when));
            }
        return NetworkOutcome<CommentBatch>.Success(new CommentBatch(comments, NetworkHttp.String(root, "nextPageToken")));
    }

    private static long? Count(JsonElement? stats, string name)
    {
        if (stats is not { ValueKind: JsonValueKind.Object } s || !s.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        return v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out var m) ? m : null;
    }

    public async Task<NetworkOutcome<YouTubeUploaded>> UploadAsync(YouTubeUpload upload, CancellationToken ct)
    {
        var o = options.Value.YouTube;
        var video = upload.Video;
        var access = await AccessTokenAsync(upload.RefreshToken, ct);
        if (!access.Ok) return NetworkOutcome<YouTubeUploaded>.Fail(access.Error!.Kind, access.Error.Message, access.Error.RetryAfter);
        var token = access.Value!;
        var chunk = Math.Max(1, o.ChunkMegabytes) * 1024 * 1024 / ChunkUnit * ChunkUnit;

        // The file's size and type first (a file opened at 0, closed again): the session and the status question both need them.
        NetworkOutcome<VideoFile> opened = await upload.OpenAt(0, ct);
        if (!opened.Ok) return NetworkOutcome<YouTubeUploaded>.Fail(opened.Error!.Kind, opened.Error.Message, opened.Error.RetryAfter);
        var total = opened.Value!.Length;
        var type = opened.Value.ContentType;
        await opened.Value.DisposeAsync();
        if (total <= 0) return NetworkOutcome<YouTubeUploaded>.Fail(NetworkErrorKind.Rejected, "The video file is empty.");

        var session = video.ResumeSessionUri;
        long offset = 0;
        if (session is not null)
        {
            var status = await AskStatusAsync(session, total, token, ct);
            if (!status.Ok) return NetworkOutcome<YouTubeUploaded>.Fail(status.Error!.Kind, status.Error.Message, status.Error.RetryAfter);
            if (status.Value.Done is { } done) return Completed(done, upload, session, token);
            if (status.Value.Lost)
            {
                if (video.SessionLost is { } lost) await lost(ct);
                session = null;
            }
            else offset = status.Value.Offset;
        }

        if (session is null)
        {
            var started = await StartSessionAsync(upload, total, type, token, ct);
            if (!started.Ok) return NetworkOutcome<YouTubeUploaded>.Fail(started.Error!.Kind, started.Error.Message, started.Error.RetryAfter);
            session = started.Value!;
            if (video.SessionStarted is { } began) await began(session, total, ct);
            offset = 0;
        }

        VideoFile? file = null;
        long filePos = -1;
        try
        {
            while (offset < total)
            {
                if (file is null || filePos != offset)
                {
                    if (file is not null) await file.DisposeAsync();
                    file = null;
                    var again = await upload.OpenAt(offset, ct);
                    if (!again.Ok) return NetworkOutcome<YouTubeUploaded>.Fail(again.Error!.Kind, again.Error.Message, again.Error.RetryAfter);
                    file = again.Value!;
                    filePos = offset;
                }

                var size = (int)Math.Min(chunk, total - offset);
                var buffer = new byte[size];
                var read = 0;
                while (read < size)
                {
                    var n = await file.Content.ReadAsync(buffer.AsMemory(read, size - read), ct);
                    if (n == 0) break;
                    read += n;
                }
                if (read < size) return NetworkOutcome<YouTubeUploaded>.Fail(NetworkErrorKind.Unavailable, "The video file ended before its size. Try again.");
                filePos += size;

                var sent = await SendAsync(() =>
                {
                    var put = new HttpRequestMessage(HttpMethod.Put, session) { Content = new ByteArrayContent(buffer) };
                    put.Content.Headers.ContentType = new MediaTypeHeaderValue(type);
                    put.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + size - 1, total);
                    return put;
                }, token, ct);
                if (!sent.Ok) return NetworkOutcome<YouTubeUploaded>.Fail(sent.Error!.Kind, sent.Error.Message, sent.Error.RetryAfter);
                var reply = sent.Value;

                if (reply.Status is 200 or 201) return Completed(reply, upload, session, token);
                if (reply.Status == 308)
                {
                    offset = ConfirmedOffset(reply.Headers);
                    if (video.Progress is { } progress) await progress(offset, ct);
                    continue;
                }
                if (reply.Status is 404 or 410)
                {
                    // YouTube no longer knows the session (they expire): forget it; the next try starts the upload again.
                    if (video.SessionLost is { } lost) await lost(ct);
                    return NetworkOutcome<YouTubeUploaded>.Fail(NetworkErrorKind.Unavailable, "The upload session expired; the next try starts the upload again.");
                }
                var failed = Failure(reply, upload.RefreshToken, token, session);
                return (failed ?? NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.Unavailable, "YouTube answered the upload in an unexpected way.")).As<YouTubeUploaded>();
            }
            return NetworkOutcome<YouTubeUploaded>.Fail(NetworkErrorKind.Unavailable, "YouTube did not confirm the finished upload. Try again.");
        }
        finally { if (file is not null) await file.DisposeAsync(); }
    }

    private async Task<NetworkOutcome<string>> StartSessionAsync(YouTubeUpload upload, long total, string type, string token, CancellationToken ct)
    {
        var o = options.Value.YouTube;
        var video = upload.Video;
        var snippet = new Dictionary<string, object?>
        {
            ["title"] = video.Title, ["description"] = upload.Description, ["tags"] = video.Tags, ["categoryId"] = video.CategoryId
        };
        if (video.Language is not null) { snippet["defaultLanguage"] = video.Language; snippet["defaultAudioLanguage"] = video.Language; }
        var body = JsonSerializer.Serialize(new
        {
            snippet,
            status = new { privacyStatus = video.Privacy.ToString().ToLowerInvariant(), selfDeclaredMadeForKids = video.MadeForKids, embeddable = true }
        });

        var sent = await SendAsync(() =>
        {
            var post = new HttpRequestMessage(HttpMethod.Post, $"{o.UploadUrl}?uploadType=resumable&part=snippet,status")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            post.Headers.TryAddWithoutValidation("X-Upload-Content-Length", total.ToString(System.Globalization.CultureInfo.InvariantCulture));
            post.Headers.TryAddWithoutValidation("X-Upload-Content-Type", type);
            return post;
        }, token, ct);
        if (!sent.Ok) return NetworkOutcome<string>.Fail(sent.Error!.Kind, sent.Error.Message, sent.Error.RetryAfter);
        var failed = Failure(sent.Value, upload.RefreshToken, token);
        if (failed is not null) return failed.As<string>();
        var location = sent.Value.Headers.Location?.AbsoluteUri;
        return string.IsNullOrEmpty(location)
            ? NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "YouTube did not return an upload session.")
            : NetworkOutcome<string>.Success(location);
    }

    private readonly record struct SessionStatus(long Offset, bool Lost, Raw? Done);

    /// <summary>Asks where an unfinished upload stands (<c>Content-Range: bytes */total</c>): the offset to continue from, a finished video, or a lost session.</summary>
    private async Task<NetworkOutcome<SessionStatus>> AskStatusAsync(string session, long total, string token, CancellationToken ct)
    {
        var asked = await SendAsync(() =>
        {
            var put = new HttpRequestMessage(HttpMethod.Put, session) { Content = new ByteArrayContent([]) };
            put.Content.Headers.ContentRange = new ContentRangeHeaderValue(total);
            return put;
        }, token, ct);
        if (!asked.Ok) return NetworkOutcome<SessionStatus>.Fail(asked.Error!.Kind, asked.Error.Message, asked.Error.RetryAfter);
        var r = asked.Value;
        if (r.Status is 200 or 201) return NetworkOutcome<SessionStatus>.Success(new SessionStatus(total, false, r));
        if (r.Status == 308) return NetworkOutcome<SessionStatus>.Success(new SessionStatus(ConfirmedOffset(r.Headers), false, null));
        if (r.Status is 404 or 410) return NetworkOutcome<SessionStatus>.Success(new SessionStatus(0, true, null));
        var failed = Failure(r, null, token, session);
        return (failed ?? NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.Unavailable, "YouTube did not say where the upload stands.")).As<SessionStatus>();
    }

    /// <summary>A 308's <c>Range: bytes=0-N</c> says N+1 bytes are stored; no Range header: none.</summary>
    private static long ConfirmedOffset(HttpResponseHeaders headers)
    {
        if (!headers.TryGetValues("Range", out var values)) return 0;
        var text = values.FirstOrDefault() ?? "";
        var dash = text.LastIndexOf('-');
        return dash >= 0 && long.TryParse(text[(dash + 1)..], out var last) && last >= 0 ? last + 1 : 0;
    }

    private NetworkOutcome<YouTubeUploaded> Completed(Raw reply, YouTubeUpload upload, string session, string token)
    {
        var root = reply.Json?.RootElement;
        var id = NetworkHttp.String(root, "id");
        if (id is null || !YouTubeEmbed.IsVideoId(id))
        {
            log.LogWarning("YouTube finished the upload without a usable video id");
            return NetworkOutcome<YouTubeUploaded>.Fail(NetworkErrorKind.Unavailable, "YouTube answered the finished upload without the video's id. Check the channel before sending again.");
        }
        var privacy = NetworkHttp.String(NetworkHttp.Child(root, "status"), "privacyStatus")?.ToLowerInvariant() switch
        {
            "public" => VideoPrivacy.Public,
            "unlisted" => VideoPrivacy.Unlisted,
            _ => VideoPrivacy.Private // also when YouTube says nothing: never claim a wider privacy than it confirmed
        };
        return NetworkOutcome<YouTubeUploaded>.Success(new YouTubeUploaded(id, privacy));
    }

    /// <summary>The short-lived access token for a refresh token (refresh_token grant). <c>invalid_grant</c> means the grant was revoked or expired: connect again.</summary>
    private async Task<NetworkOutcome<string>> AccessTokenAsync(string refreshToken, CancellationToken ct)
    {
        var o = options.Value.YouTube;
        var app = await NetworkHttp.AppAsync(apps, options.Value, SocialNetworkKeys.YouTube, ct);
        if (app is null) return NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, NetworkHttp.NoApp);
        _secret = app.ClientSecret;
        Raw raw;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, o.TokenUrl)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken, ["client_id"] = app.ClientId, ["client_secret"] = app.ClientSecret
                })
            };
            raw = await ReadAsync(request, ct);
        }
        catch (NetworkDown)
        {
            return NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "Google could not be reached. Try again later.");
        }
        if (raw.Status >= 500) return NetworkOutcome<string>.Fail(NetworkErrorKind.Unavailable, "Google had a problem. Try again later.");
        if (raw.Status == 429) return NetworkOutcome<string>.Fail(NetworkErrorKind.RateLimited, "Google asks to slow down. Try again later.", raw.RetryAfter);
        var access = raw.Json is null ? null : NetworkHttp.String(raw.Json.RootElement, "access_token");
        if (raw.Status is >= 200 and < 300 && access is not null) return NetworkOutcome<string>.Success(access);
        log.LogWarning("Google token refresh failed with {Status}", raw.Status);
        return NetworkOutcome<string>.Fail(NetworkErrorKind.Token, "Google refused the channel's access (it was revoked or expired). Connect the account again.");
    }

    private async Task<NetworkOutcome<Raw>> SendAsync(Func<HttpRequestMessage> build, string accessToken, CancellationToken ct)
    {
        try
        {
            using var request = build();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            return NetworkOutcome<Raw>.Success(await ReadAsync(request, ct));
        }
        catch (NetworkDown)
        {
            return NetworkOutcome<Raw>.Fail(NetworkErrorKind.Unavailable, "YouTube could not be reached. Try again later.");
        }
    }

    /// <summary>Sends and reads the answer, keeping the headers (the session address and the confirmed range are in them). A connection failure is <see cref="NetworkDown"/>.</summary>
    private async Task<Raw> ReadAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            using var response = await clients.CreateClient(YouTubeNetwork.ClientName).SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            JsonDocument? json = null;
            try { if (body.Length > 0) json = JsonDocument.Parse(body); } catch (JsonException) { }
            return new Raw((int)response.StatusCode, response.Headers, json, response.Headers.RetryAfter?.Delta);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException && !ct.IsCancellationRequested)
        {
            throw new NetworkDown(); // the message can hold the address (the session): say nothing of it
        }
    }

    /// <summary>
    /// null: the answer is a success (2xx). Otherwise the failure, classified. The quota (a 403 <c>quotaExceeded</c> or
    /// <c>uploadLimitExceeded</c>) is a wait, not a refusal; a 401 or a 403 about the permission is the token's.
    /// </summary>
    private NetworkOutcome<JsonDocument>? Failure(Raw reply, string? refreshToken, string accessToken, string? session = null)
    {
        if (reply.Status is >= 200 and < 300 && reply.Status != 308) return null;
        var error = NetworkHttp.Child(reply.Json?.RootElement, "error");
        var reason = ReasonOf(error);
        var text = Redact.Secrets(NetworkHttp.String(error, "message"), refreshToken, accessToken, session, _secret ?? options.Value.YouTube.ClientSecret);
        log.LogWarning("YouTube error {Status} reason {Reason}", reply.Status, reason);

        if (reply.Status >= 500) return NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.Unavailable, "YouTube had a problem. Try again later.");
        if (reply.Status == 429 || reason is "quotaExceeded" or "rateLimitExceeded" or "userRateLimitExceeded" or "dailyLimitExceeded")
            return NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.RateLimited, "YouTube's daily quota for this platform is used up. The upload is tried again later.", reply.RetryAfter ?? TimeSpan.FromHours(1));
        if (reason is "uploadLimitExceeded")
            return NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.RateLimited, "This channel reached YouTube's upload limit for now. Try again later.", reply.RetryAfter ?? TimeSpan.FromHours(6));
        if (reply.Status == 401 || reason is "authError" or "insufficientPermissions")
            return NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.Token, "YouTube refused the channel's access (it was revoked or lacks the permission). Connect the account again.");
        return NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.Rejected, string.IsNullOrWhiteSpace(text) ? "YouTube refused the request." : "YouTube refused it: " + text);
    }

    private static string? ReasonOf(JsonElement? error)
    {
        if (NetworkHttp.Child(error, "errors") is { ValueKind: JsonValueKind.Array } list && list.GetArrayLength() > 0) return NetworkHttp.String(list[0], "reason");
        return NetworkHttp.String(error, "status");
    }
}

internal static class OutcomeExtensions
{
    /// <summary>The same failure as another outcome type.</summary>
    public static NetworkOutcome<T> As<T>(this NetworkOutcome<JsonDocument> failed) => NetworkOutcome<T>.Fail(failed.Error!.Kind, failed.Error.Message, failed.Error.RetryAfter);
    public static NetworkOutcome<T> As<T, TFrom>(this NetworkOutcome<TFrom> failed) => NetworkOutcome<T>.Fail(failed.Error!.Kind, failed.Error.Message, failed.Error.RetryAfter);
}
