using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>
/// Facebook Pages over the Graph API. The Page access token comes from the OAuth sign-in (<see cref="FacebookOAuth"/>) and is
/// sent in the <c>Authorization</c> header, never in an address or a log. A post is a link post to the Page's feed (the card's
/// lead image comes from the story's Open Graph tags, so Seo's checks matter) or, with <c>Social:Facebook:PostMode=photo</c>, the
/// lead image as a photo with the text and link in its caption. The base address and API version are settings.
/// </summary>
public sealed class FacebookNetwork(IHttpClientFactory clients, IOptions<SocialOptions> options, ILogger<FacebookNetwork> log) : ISocialNetwork
{
    public const string ClientName = "social-facebook";
    /// <summary>A post's text limit on Facebook; unverified, check it on Meta's pages.</summary>
    public const int TextLimit = 63206;

    public string Key => SocialNetworkKeys.Facebook;

    public int Limit(bool withImage) => TextLimit;

    /// <summary>The message's characters by code point. In photo mode the caption also holds the link, which the limit leaves room for.</summary>
    public int Measure(string text, string linkUrl) => TeaserText.Count(text);

    public async Task<NetworkOutcome<ConnectedTarget>> ConnectAsync(ConnectRequest request, CancellationToken ct)
    {
        var page = await CallAsync(HttpMethod.Get, request.Credential, $"{Uri.EscapeDataString(request.Target)}?fields=id,name", null, ct);
        if (!page.Ok) return NetworkOutcome<ConnectedTarget>.Fail(page.Error!.Kind, page.Error.Message, page.Error.RetryAfter);
        var root = page.Value!.RootElement;
        var id = NetworkHttp.String(root, "id");
        if (id is null) return NetworkOutcome<ConnectedTarget>.Fail(NetworkErrorKind.Rejected, "Facebook did not return the Page.");
        return NetworkOutcome<ConnectedTarget>.Success(new ConnectedTarget(id, NetworkHttp.String(root, "name") ?? id));
    }

    public async Task<NetworkOutcome<PublishedItem>> PublishAsync(PublishRequest request, CancellationToken ct)
    {
        var photo = request.ImageUrl is not null && string.Equals(options.Value.Facebook.PostMode, "photo", StringComparison.OrdinalIgnoreCase);
        var page = Uri.EscapeDataString(request.Target);
        NetworkOutcome<JsonDocument> sent = photo
            ? await CallAsync(HttpMethod.Post, request.Credential, page + "/photos", new Dictionary<string, string>
            {
                ["url"] = request.ImageUrl!, ["caption"] = request.Text + "\n\n" + request.LinkUrl, ["published"] = "true"
            }, ct)
            : await CallAsync(HttpMethod.Post, request.Credential, page + "/feed", new Dictionary<string, string>
            {
                ["message"] = request.Text, ["link"] = request.LinkUrl
            }, ct);
        if (!sent.Ok) return NetworkOutcome<PublishedItem>.Fail(sent.Error!.Kind, sent.Error.Message, sent.Error.RetryAfter);

        var root = sent.Value!.RootElement;
        var id = NetworkHttp.String(root, "post_id") ?? NetworkHttp.String(root, "id");
        if (id is null) return NetworkOutcome<PublishedItem>.Fail(NetworkErrorKind.Unavailable, "Facebook answered without the post id.");
        return NetworkOutcome<PublishedItem>.Success(new PublishedItem(id, "https://www.facebook.com/" + id));
    }

    public async Task<NetworkOutcome<bool>> DeleteAsync(DeleteRequest request, CancellationToken ct)
    {
        var deleted = await CallAsync(HttpMethod.Delete, request.Credential, Uri.EscapeDataString(request.ExternalId), null, ct);
        if (!deleted.Ok) return NetworkOutcome<bool>.Fail(deleted.Error!.Kind, deleted.Error.Message, deleted.Error.RetryAfter);
        var success = deleted.Value!.RootElement is { ValueKind: JsonValueKind.Object } r && r.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;
        return success ? NetworkOutcome<bool>.Success(true) : NetworkOutcome<bool>.Fail(NetworkErrorKind.Rejected, "Facebook did not delete the post.");
    }

    public bool SupportsStats => true;
    public bool SupportsComments => true;

    /// <summary>
    /// Reactions, shares and comment totals of a Page post from one Graph call (<c>summary(true).limit(0)</c> asks for the count only).
    /// Views are not read (they need the Page's insights and another permission), so they stay null.
    /// </summary>
    public async Task<NetworkOutcome<PostStats>> ReadStatsAsync(StatsRequest request, CancellationToken ct)
    {
        var call = await CallAsync(HttpMethod.Get, request.Credential, Uri.EscapeDataString(request.ExternalId) + "?fields=shares,reactions.summary(true).limit(0),comments.summary(true).limit(0)", null, ct);
        if (!call.Ok) return NetworkOutcome<PostStats>.Fail(call.Error!.Kind, call.Error.Message, call.Error.RetryAfter);
        var root = call.Value!.RootElement;
        return NetworkOutcome<PostStats>.Success(new PostStats(null, Total(root, "reactions"), NetworkHttp.Child(root, "shares") is { } s && s.TryGetProperty("count", out var c) && c.TryGetInt64(out var n) ? n : 0, Total(root, "comments")));
    }

    private static long? Total(JsonElement root, string field) =>
        NetworkHttp.Child(NetworkHttp.Child(root, field), "summary") is { } sum && sum.TryGetProperty("total_count", out var t) && t.TryGetInt64(out var n) ? n : null;

    /// <summary>One page of the post's comments, newest first. Only the commenter's name is read (Meta often leaves it out).</summary>
    public async Task<NetworkOutcome<CommentBatch>> ReadCommentsAsync(CommentsRequest request, CancellationToken ct)
    {
        var path = Uri.EscapeDataString(request.ExternalId) + $"/comments?fields=id,message,created_time,parent{{id}},from{{name}}&order=reverse_chronological&limit={Math.Clamp(request.Max, 1, 100)}"
                   + (request.Cursor is { Length: > 0 } ? "&after=" + Uri.EscapeDataString(request.Cursor) : "");
        var call = await CallAsync(HttpMethod.Get, request.Credential, path, null, ct);
        if (!call.Ok) return NetworkOutcome<CommentBatch>.Fail(call.Error!.Kind, call.Error.Message, call.Error.RetryAfter);
        var root = call.Value!.RootElement;
        var list = new List<NetworkComment>();
        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            foreach (var item in data.EnumerateArray())
            {
                var id = NetworkHttp.String(item, "id");
                var message = NetworkHttp.String(item, "message");
                if (id is null || string.IsNullOrWhiteSpace(message)) continue;
                var when = DateTimeOffset.TryParse(NetworkHttp.String(item, "created_time"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : DateTimeOffset.UtcNow;
                list.Add(new NetworkComment(id, NetworkHttp.String(NetworkHttp.Child(item, "from"), "name"), message, when, NetworkHttp.String(NetworkHttp.Child(item, "parent"), "id")));
            }
        var next = NetworkHttp.String(NetworkHttp.Child(NetworkHttp.Child(root, "paging"), "cursors"), "after");
        var hasNext = NetworkHttp.Child(root, "paging") is { } p && p.TryGetProperty("next", out _);
        return NetworkOutcome<CommentBatch>.Success(new CommentBatch(list, hasNext ? next : null));
    }

    private async Task<NetworkOutcome<JsonDocument>> CallAsync(HttpMethod method, string token, string path, Dictionary<string, string>? form, CancellationToken ct)
    {
        var o = options.Value.Facebook;
        var url = $"{o.GraphBaseUrl.TrimEnd('/')}/{o.ApiVersion.Trim('/')}/{path}";
        NetworkReply reply;
        try
        {
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (form is not null) request.Content = new FormUrlEncodedContent(form);
            reply = await NetworkHttp.SendAsync(clients.CreateClient(ClientName), request, ct);
        }
        catch (NetworkDown)
        {
            log.LogWarning("Facebook {Method}: no answer", method.Method);
            return NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.Unavailable, "Facebook could not be reached. Try again later.");
        }

        if (reply.IsSuccess && reply.Json is not null && NetworkHttp.Child(reply.Json.RootElement, "error") is null)
            return NetworkOutcome<JsonDocument>.Success(reply.Json);
        return GraphErrors.Fail<JsonDocument>(reply, token, o.AppSecret, log);
    }
}

/// <summary>Turns a Graph API error into a <see cref="NetworkError"/> (shared by the provider and the sign-in).</summary>
internal static class GraphErrors
{
    public static NetworkOutcome<T> Fail<T>(NetworkReply reply, string? token, string? appSecret, ILogger log)
    {
        var (kind, message) = Classify(reply, token, appSecret, log);
        return NetworkOutcome<T>.Fail(kind, message, reply.RetryAfter);
    }

    private static (NetworkErrorKind Kind, string Message) Classify(NetworkReply reply, string? token, string? appSecret, ILogger log)
    {
        var error = NetworkHttp.Child(reply.Json?.RootElement, "error");
        var code = error is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty("code", out var c) && c.TryGetInt32(out var n) ? n : 0;
        var text = Redact.Secrets(NetworkHttp.String(error, "message"), token, appSecret);
        log.LogWarning("Graph API error {Status} code {Code}", reply.Status, code);

        if (reply.Status >= 500 || code is 1 or 2)
            return (NetworkErrorKind.Unavailable, "Facebook had a problem. Try again later.");
        if (reply.Status == 429 || code is 4 or 17 or 32 or 341 or 613 || (code >= 80000 && code < 80100))
            return (NetworkErrorKind.RateLimited, "Facebook asks to slow down. Try again later.");
        if (reply.Status == 401 || code is 102 or 190 or 10 || (code >= 200 && code < 300))
            return (NetworkErrorKind.Token, "Facebook refused the Page's access (the token expired, was revoked or lacks the permission). Connect the account again.");
        return (NetworkErrorKind.Rejected, string.IsNullOrWhiteSpace(text) ? "Facebook refused the request." : "Facebook refused it: " + text);
    }
}
