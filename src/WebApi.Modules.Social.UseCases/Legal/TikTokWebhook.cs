using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Legal;

/// <summary>What the module needs from TikTok's <c>authorization.removed</c> webhook: who (the open id the account was connected under) and why (TikTok's reason code).</summary>
public sealed record TikTokRemoval(string OpenId, int Reason)
{
    /// <summary>TikTok's reason 2: the person deleted their TikTok account.</summary>
    public const int AccountDeleted = 2;
}

/// <summary>
/// Reads and verifies a TikTok webhook. The <c>TikTok-Signature</c> header is <c>t=&lt;unix seconds&gt;,s=&lt;hex&gt;</c>; the signature is HMAC-SHA256 over
/// <c>t + "." + raw body</c> with the app's client secret as the key. The body is only read after the signature, compared in constant time, matches, and a timestamp too
/// far from now is refused (a replay guard; TikTok gives no tolerance, <see cref="LegalPagesOptions.WebhookToleranceSeconds"/> is ours).
/// </summary>
public static class TikTokWebhook
{
    public static string Sign(string clientSecret, long timestamp, string body) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(clientSecret), Encoding.UTF8.GetBytes(timestamp + "." + body))).ToLowerInvariant();

    /// <summary>The reason is a short constant for the log; it never holds the signature, the body or the secret.</summary>
    public static bool TryRead(string? header, string body, string clientKey, string clientSecret, DateTimeOffset now, TimeSpan tolerance, out TikTokRemoval? removal, out string refusal)
    {
        removal = null;
        if (clientSecret.Length == 0) { refusal = "not-configured"; return false; }
        if (string.IsNullOrWhiteSpace(header) || header.Length > 300) { refusal = "no-signature"; return false; }

        string? t = null, s = null;
        foreach (var part in header.Split(','))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2) continue;
            if (pair[0].Trim() == "t") t = pair[1].Trim(); else if (pair[0].Trim() == "s") s = pair[1].Trim();
        }
        if (t is null || s is null || !long.TryParse(t, out var seconds)) { refusal = "malformed-signature"; return false; }

        var expected = Sign(clientSecret, seconds, body);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(s.ToLowerInvariant())))
        { refusal = "bad-signature"; return false; }
        if (Math.Abs((now - DateTimeOffset.FromUnixTimeSeconds(seconds)).TotalSeconds) > tolerance.TotalSeconds) { refusal = "stale"; return false; }

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { refusal = "bad-body"; return false; }
            string? Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (Str("event") != "authorization.removed") { refusal = "other-event"; return false; }
            if (Str("client_key") is { } key && clientKey.Length > 0 && key != clientKey) { refusal = "other-app"; return false; }
            var openId = Str("user_openid");
            if (string.IsNullOrWhiteSpace(openId) || openId.Length > Core.Accounts.SocialAccount.ExternalIdLength) { refusal = "bad-body"; return false; }

            var reason = 0;
            if (Str("content") is { } content)
            {
                using var inner = JsonDocument.Parse(content);
                if (inner.RootElement.ValueKind == JsonValueKind.Object && inner.RootElement.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.Number) reason = r.GetInt32();
            }
            removal = new TikTokRemoval(openId, reason);
            refusal = "";
            return true;
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException)
        {
            refusal = "bad-body";
            return false;
        }
    }
}

public enum TikTokWebhookOutcome { Done, NotConfigured, Invalid, Failed }

/// <summary>
/// TikTok's <c>authorization.removed</c> webhook (set as the callback URL in TikTok's developer portal). TikTok has revoked the access token already, so the person's
/// accounts are disconnected in every tenant without a revoke call. When the person deleted their TikTok account (reason 2), the comments and numbers read for their
/// posts go too. Other events and other apps are refused, nothing is stored from a call whose signature does not match, and the open id is never logged.
/// </summary>
public sealed class TikTokWebhookService(IMetaDeauthorization deauthorization, IMetaErasure erasure, IOptions<SocialOptions> options, TimeProvider clock, ILoggerFactory loggers)
{
    private static readonly string[] TikTok = [SocialNetworkKeys.TikTok];
    private readonly ILogger _log = loggers.CreateLogger("soft.square.net.WebApi.Modules.Social.UseCases.Legal.TikTokWebhook");

    public async Task<TikTokWebhookOutcome> ReceiveAsync(string? signature, string body, CancellationToken ct)
    {
        var o = options.Value;
        if (!TikTokWebhook.TryRead(signature, body, o.TikTok.ClientId, o.TikTok.ClientSecret, clock.GetUtcNow(), TimeSpan.FromSeconds(Math.Max(1, o.Legal.WebhookToleranceSeconds)), out var removal, out var refusal))
        {
            _log.LogWarning("A TikTok webhook was refused: {Reason}", refusal);
            return refusal == "not-configured" ? TikTokWebhookOutcome.NotConfigured : TikTokWebhookOutcome.Invalid;
        }
        try
        {
            var accounts = removal!.Reason == TikTokRemoval.AccountDeleted
                ? (await erasure.EraseAsync(TikTok, removal.OpenId, ct, byExternalId: true)).Accounts
                : await deauthorization.DisconnectAsync(TikTok, removal.OpenId, ct, byExternalId: true);
            _log.LogInformation("A TikTok authorization.removed (reason {Reason}) disconnected {Count} account(s)", removal.Reason, accounts);
            return TikTokWebhookOutcome.Done;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.LogWarning("A TikTok webhook could not be carried out: {Error}", e.GetType().Name);
            return TikTokWebhookOutcome.Failed;
        }
    }
}
