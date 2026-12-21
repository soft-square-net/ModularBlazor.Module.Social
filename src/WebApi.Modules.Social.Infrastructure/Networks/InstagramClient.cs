using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>
/// Instagram's content publishing and reading over the Graph API (written from Meta's documentation, <b>never run against Meta</b>). The token is the linked Page's and goes in the
/// Authorization header only. A post is two steps: a media container for the public image address, a wait until Meta says it is ready, then <c>media_publish</c>.
/// </summary>
public sealed class InstagramClient(IHttpClientFactory clients, IOptions<SocialOptions> options, ILogger<InstagramClient> log) : IInstagramClient
{
    public async Task<NetworkOutcome<ConnectedTarget>> GetAccountAsync(string token, string igUserId, CancellationToken ct)
    {
        var call = await CallAsync(HttpMethod.Get, token, Uri.EscapeDataString(igUserId) + "?fields=id,username", null, ct);
        if (!call.Ok) return Re<ConnectedTarget>(call.Error!);
        var id = NetworkHttp.String(call.Value!.RootElement, "id");
        return id is null
            ? NetworkOutcome<ConnectedTarget>.Fail(NetworkErrorKind.Rejected, "Instagram did not return the account.")
            : NetworkOutcome<ConnectedTarget>.Success(new ConnectedTarget(id, "@" + (NetworkHttp.String(call.Value.RootElement, "username") ?? id)));
    }

    public async Task<NetworkOutcome<PublishedItem>> PublishImageAsync(string token, string igUserId, string imageUrl, string caption, CancellationToken ct)
    {
        var ig = Uri.EscapeDataString(igUserId);
        var made = await CallAsync(HttpMethod.Post, token, ig + "/media", new Dictionary<string, string> { ["image_url"] = imageUrl, ["caption"] = caption }, ct);
        if (!made.Ok) return Re<PublishedItem>(made.Error!);
        var container = NetworkHttp.String(made.Value!.RootElement, "id");
        if (container is null) return NetworkOutcome<PublishedItem>.Fail(NetworkErrorKind.Unavailable, "Instagram answered without the media container.");

        var ready = await WaitReadyAsync(token, container, ct);
        if (!ready.Ok) return Re<PublishedItem>(ready.Error!);

        var published = await CallAsync(HttpMethod.Post, token, ig + "/media_publish", new Dictionary<string, string> { ["creation_id"] = container }, ct);
        if (!published.Ok) return Re<PublishedItem>(published.Error!);
        var mediaId = NetworkHttp.String(published.Value!.RootElement, "id");
        if (mediaId is null) return NetworkOutcome<PublishedItem>.Fail(NetworkErrorKind.Unavailable, "Instagram answered without the post's id.");

        var link = await CallAsync(HttpMethod.Get, token, Uri.EscapeDataString(mediaId) + "?fields=permalink", null, ct);
        var permalink = link.Ok ? NetworkHttp.String(link.Value!.RootElement, "permalink") : null; // the post is out; a missing link is not a failure
        return NetworkOutcome<PublishedItem>.Success(new PublishedItem(mediaId, permalink ?? "https://www.instagram.com/"));
    }

    /// <summary>Looks at the container's status until it is FINISHED. ERROR and EXPIRED are the image's fault (rejected); running out of looks is a wait (unavailable).</summary>
    private async Task<NetworkOutcome<bool>> WaitReadyAsync(string token, string container, CancellationToken ct)
    {
        var o = options.Value.Instagram;
        for (var i = 0; i < Math.Max(1, o.StatusPollAttempts); i++)
        {
            var status = await CallAsync(HttpMethod.Get, token, Uri.EscapeDataString(container) + "?fields=status_code", null, ct);
            if (!status.Ok) return Re<bool>(status.Error!);
            switch (NetworkHttp.String(status.Value!.RootElement, "status_code"))
            {
                case "FINISHED": return NetworkOutcome<bool>.Success(true);
                case "ERROR" or "EXPIRED":
                    return NetworkOutcome<bool>.Fail(NetworkErrorKind.Rejected, "Instagram could not process the image (it must be a public https JPEG, within Instagram's size and shape limits).");
            }
            if (o.StatusPollSeconds > 0) await Task.Delay(TimeSpan.FromSeconds(o.StatusPollSeconds), ct);
        }
        return NetworkOutcome<bool>.Fail(NetworkErrorKind.Unavailable, "Instagram is still processing the image. Try again later.");
    }

    public async Task<NetworkOutcome<PostStats>> GetStatsAsync(string token, string mediaId, CancellationToken ct)
    {
        var call = await CallAsync(HttpMethod.Get, token, Uri.EscapeDataString(mediaId) + "?fields=like_count,comments_count", null, ct);
        if (!call.Ok) return Re<PostStats>(call.Error!);
        var root = call.Value!.RootElement;
        long? Get(string n) => root.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var x) ? x : null;
        // Views and shares are not read (insights need other permissions and metrics that differ by media type): they stay unknown.
        return NetworkOutcome<PostStats>.Success(new PostStats(null, Get("like_count"), null, Get("comments_count")));
    }

    public async Task<NetworkOutcome<CommentBatch>> ListCommentsAsync(string token, string mediaId, string? cursor, int max, CancellationToken ct)
    {
        var path = Uri.EscapeDataString(mediaId) + $"/comments?fields=id,text,timestamp,username&limit={Math.Clamp(max, 1, 100)}" + (cursor is { Length: > 0 } ? "&after=" + Uri.EscapeDataString(cursor) : "");
        var call = await CallAsync(HttpMethod.Get, token, path, null, ct);
        if (!call.Ok) return Re<CommentBatch>(call.Error!);
        var root = call.Value!.RootElement;
        var list = new List<NetworkComment>();
        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            foreach (var item in data.EnumerateArray())
            {
                var id = NetworkHttp.String(item, "id");
                var text = NetworkHttp.String(item, "text");
                if (id is null || string.IsNullOrWhiteSpace(text)) continue;
                var when = DateTimeOffset.TryParse(NetworkHttp.String(item, "timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : DateTimeOffset.UtcNow;
                list.Add(new NetworkComment(id, NetworkHttp.String(item, "username"), text, when)); // the handle is the display name Instagram gives; no id is kept
            }
        var next = NetworkHttp.String(NetworkHttp.Child(NetworkHttp.Child(root, "paging"), "cursors"), "after");
        var hasNext = NetworkHttp.Child(root, "paging") is { } p && p.TryGetProperty("next", out _);
        return NetworkOutcome<CommentBatch>.Success(new CommentBatch(list, hasNext ? next : null));
    }

    private static NetworkOutcome<T> Re<T>(NetworkError e) => NetworkOutcome<T>.Fail(e.Kind, e.Message, e.RetryAfter);

    private async Task<NetworkOutcome<JsonDocument>> CallAsync(HttpMethod method, string token, string path, Dictionary<string, string>? form, CancellationToken ct)
    {
        var f = options.Value.Facebook;
        NetworkReply reply;
        try
        {
            using var request = new HttpRequestMessage(method, $"{f.GraphBaseUrl.TrimEnd('/')}/{f.ApiVersion.Trim('/')}/{path}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (form is not null) request.Content = new FormUrlEncodedContent(form);
            reply = await NetworkHttp.SendAsync(clients.CreateClient(FacebookNetwork.ClientName), request, ct);
        }
        catch (NetworkDown)
        {
            log.LogWarning("Instagram {Method}: no answer", method.Method);
            return NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.Unavailable, "Instagram could not be reached. Try again later.");
        }
        if (reply.IsSuccess && reply.Json is not null && NetworkHttp.Child(reply.Json.RootElement, "error") is null) return NetworkOutcome<JsonDocument>.Success(reply.Json);
        return GraphErrors.Fail<JsonDocument>(reply, token, f.AppSecret, log);
    }
}
