using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>
/// Telegram channels over the Bot API: the tenant's admin gives a bot token (BotFather) and the channel, the bot is made an
/// administrator of the channel that may post, and the module sends <c>sendMessage</c> or <c>sendPhoto</c> in HTML mode
/// (the text is escaped; the story's link is one anchor on its own line, so Arabic text and a left-to-right address do not
/// mix). The token is in the path of each call: it is never logged (the HttpClient's own logging is removed, the logger
/// here writes the method and status only), and an error's text is cleaned of it before it is kept.
/// </summary>
public sealed class TelegramNetwork(IHttpClientFactory clients, IOptions<SocialOptions> options, ILogger<TelegramNetwork> log) : ISocialNetwork
{
    public const string ClientName = "social-telegram";
    public const int CaptionLimit = 1024;
    public const int MessageLimit = 4096;

    public string Key => SocialNetworkKeys.Telegram;

    public int Limit(bool withImage) => withImage ? CaptionLimit : MessageLimit;

    /// <summary>The visible characters: the text, a blank line and the address (what Telegram counts after it reads the markup).</summary>
    public int Measure(string text, string linkUrl) => TeaserText.Count(text) + 2 + TeaserText.Count(linkUrl);

    public async Task<NetworkOutcome<ConnectedTarget>> ConnectAsync(ConnectRequest request, CancellationToken ct)
    {
        var me = await CallAsync(request.Credential, "getMe", new { }, ct);
        if (!me.Ok) return NetworkOutcome<ConnectedTarget>.Fail(me.Error!.Kind == NetworkErrorKind.Rejected ? NetworkErrorKind.Token : me.Error.Kind,
            me.Error.Kind == NetworkErrorKind.Rejected ? "Telegram does not know this bot token." : me.Error.Message, me.Error.RetryAfter);
        var botId = NetworkHttp.String(me.Value!.RootElement.GetProperty("result"), "id");

        var chat = await CallAsync(request.Credential, "getChat", new { chat_id = request.Target }, ct);
        if (!chat.Ok) return NetworkOutcome<ConnectedTarget>.Fail(chat.Error!.Kind, chat.Error.Kind == NetworkErrorKind.Rejected
            ? "Telegram cannot find that channel, or the bot is not in it. Add the bot as an administrator first." : chat.Error.Message, chat.Error.RetryAfter);
        var chatInfo = chat.Value!.RootElement.GetProperty("result");
        var type = NetworkHttp.String(chatInfo, "type");
        if (type is not ("channel" or "supergroup"))
            return NetworkOutcome<ConnectedTarget>.Fail(NetworkErrorKind.Rejected, "That is not a channel. Give a channel's @username or numeric id.");

        var member = await CallAsync(request.Credential, "getChatMember", new { chat_id = request.Target, user_id = long.Parse(botId!, CultureInfo.InvariantCulture) }, ct);
        if (!member.Ok) return NetworkOutcome<ConnectedTarget>.Fail(member.Error!.Kind, member.Error.Message, member.Error.RetryAfter);
        var membership = member.Value!.RootElement.GetProperty("result");
        var status = NetworkHttp.String(membership, "status");
        var mayPost = status == "creator" || (status == "administrator" && (!membership.TryGetProperty("can_post_messages", out var can) || can.ValueKind != JsonValueKind.False));
        if (!mayPost)
            return NetworkOutcome<ConnectedTarget>.Fail(NetworkErrorKind.Token, "The bot is not an administrator of the channel that may post messages. Change that in the channel's settings.");

        var id = NetworkHttp.String(chatInfo, "id")!;
        return NetworkOutcome<ConnectedTarget>.Success(new ConnectedTarget(id, NetworkHttp.String(chatInfo, "title") ?? request.Target));
    }

    public async Task<NetworkOutcome<PublishedItem>> PublishAsync(PublishRequest request, CancellationToken ct)
    {
        var html = Html(request.Text, request.LinkUrl);
        NetworkOutcome<JsonDocument> sent;
        if (request.ImageUrl is not null)
        {
            sent = await CallAsync(request.Credential, "sendPhoto", new { chat_id = request.Target, photo = request.ImageUrl, caption = html, parse_mode = "HTML" }, ct);
            // Telegram could not fetch the picture (not public, too big, wrong type): the story still goes out, without it.
            if (!sent.Ok && sent.Error!.Kind == NetworkErrorKind.Rejected && PhotoProblem(sent.Error.Message))
                sent = await SendMessageAsync(request, html, ct);
        }
        else sent = await SendMessageAsync(request, html, ct);

        if (!sent.Ok) return NetworkOutcome<PublishedItem>.Fail(sent.Error!.Kind, sent.Error.Message, sent.Error.RetryAfter);
        var result = sent.Value!.RootElement.GetProperty("result");
        var messageId = NetworkHttp.String(result, "message_id");
        if (messageId is null) return NetworkOutcome<PublishedItem>.Fail(NetworkErrorKind.Unavailable, "Telegram answered without the message id.");
        return NetworkOutcome<PublishedItem>.Success(new PublishedItem(messageId, MessageUrl(request.Target, NetworkHttp.String(NetworkHttp.Child(result, "chat"), "username"), messageId)));
    }

    public async Task<NetworkOutcome<bool>> DeleteAsync(DeleteRequest request, CancellationToken ct)
    {
        if (!long.TryParse(request.ExternalId, NumberStyles.None, CultureInfo.InvariantCulture, out var messageId))
            return NetworkOutcome<bool>.Fail(NetworkErrorKind.Rejected, "That is not a Telegram message id.");
        var deleted = await CallAsync(request.Credential, "deleteMessage", new { chat_id = request.Target, message_id = messageId }, ct);
        return deleted.Ok ? NetworkOutcome<bool>.Success(true) : NetworkOutcome<bool>.Fail(deleted.Error!.Kind, deleted.Error.Message, deleted.Error.RetryAfter);
    }

    private Task<NetworkOutcome<JsonDocument>> SendMessageAsync(PublishRequest request, string html, CancellationToken ct) =>
        CallAsync(request.Credential, "sendMessage", new { chat_id = request.Target, text = html, parse_mode = "HTML", link_preview_options = new { is_disabled = false } }, ct);

    private static bool PhotoProblem(string message) =>
        message.Contains("photo", StringComparison.OrdinalIgnoreCase) || message.Contains("HTTP URL", StringComparison.OrdinalIgnoreCase)
        || message.Contains("wrong type", StringComparison.OrdinalIgnoreCase) || message.Contains("image", StringComparison.OrdinalIgnoreCase);

    /// <summary>The post's HTML: the text escaped, a blank line, the address as a link.</summary>
    public static string Html(string text, string linkUrl) =>
        Escape(text) + "\n\n<a href=\"" + Escape(linkUrl).Replace("\"", "&quot;") + "\">" + Escape(linkUrl) + "</a>";

    /// <summary>Telegram's HTML mode needs only these three escaped.</summary>
    public static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string? MessageUrl(string target, string? username, string messageId)
    {
        if (username is { Length: > 0 }) return $"https://t.me/{username}/{messageId}";
        if (target.StartsWith('@')) return $"https://t.me/{target[1..]}/{messageId}";
        return target.StartsWith("-100", StringComparison.Ordinal) ? $"https://t.me/c/{target[4..]}/{messageId}" : null;
    }

    /// <summary>One Bot API call. The token is only in the path; nothing of the request is logged or put into an error.</summary>
    private async Task<NetworkOutcome<JsonDocument>> CallAsync(string token, string method, object body, CancellationToken ct)
    {
        var url = options.Value.Telegram.ApiBaseUrl.TrimEnd('/') + "/bot" + token + "/" + method;
        NetworkReply reply;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
            reply = await NetworkHttp.SendAsync(clients.CreateClient(ClientName), request, ct);
        }
        catch (NetworkDown)
        {
            log.LogWarning("Telegram {Method}: no answer", method);
            return NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.Unavailable, "Telegram could not be reached. Try again later.");
        }

        var root = reply.Json?.RootElement;
        var ok = root is { ValueKind: JsonValueKind.Object } r && r.TryGetProperty("ok", out var okValue) && okValue.ValueKind == JsonValueKind.True;
        if (reply.IsSuccess && ok) return NetworkOutcome<JsonDocument>.Success(reply.Json!);

        var code = root is { ValueKind: JsonValueKind.Object } r2 && r2.TryGetProperty("error_code", out var c) && c.TryGetInt32(out var n) ? n : reply.Status;
        var description = Redact.Secrets(NetworkHttp.String(root, "description"), token);
        var retry = root is { ValueKind: JsonValueKind.Object } r3 && NetworkHttp.Child(r3, "parameters") is { } p && p.TryGetProperty("retry_after", out var ra) && ra.TryGetInt32(out var secs)
            ? TimeSpan.FromSeconds(secs) : reply.RetryAfter;
        log.LogWarning("Telegram {Method}: error {Code}", method, code);

        return code switch
        {
            401 or 403 => NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.Token, $"Telegram refused the bot ({description}). Connect the account again.".Trim()),
            429 => NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.RateLimited, "Telegram asks to slow down. Try again in a moment.", retry),
            >= 500 => NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.Unavailable, "Telegram had a problem. Try again later."),
            _ => NetworkOutcome<JsonDocument>.Fail(NetworkErrorKind.Rejected, string.IsNullOrWhiteSpace(description) ? "Telegram refused the request." : "Telegram refused it: " + description)
        };
    }
}
