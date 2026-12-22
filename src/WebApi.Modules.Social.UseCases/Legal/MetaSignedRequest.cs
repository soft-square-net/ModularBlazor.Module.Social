using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Legal;

/// <summary>What a valid Meta <c>signed_request</c> carries that we use: who asked, and when it was issued.</summary>
public sealed record MetaSignedPayload(string UserId, DateTimeOffset? IssuedAt);

/// <summary>
/// Reads the <c>signed_request</c> that Meta posts to the data-deletion callback: <c>base64url(signature).base64url(payload)</c>, where the
/// signature is HMAC-SHA256 of the encoded payload with the app secret and the payload is JSON with <c>algorithm</c> ("HMAC-SHA256"), <c>user_id</c>
/// and <c>issued_at</c>. The signature is compared in constant time <em>before</em> the payload is read. The secret and the request are never logged
/// or put in a message: a refusal says only why in general terms.
/// </summary>
public static class MetaSignedRequest
{
    public const int MaxLength = 4096;
    public const string Algorithm = "HMAC-SHA256";

    public static bool TryRead(string? signedRequest, string? appSecret, out MetaSignedPayload? payload, out string? refusal)
    {
        payload = null;
        if (string.IsNullOrWhiteSpace(appSecret)) { refusal = "not-configured"; return false; }
        if (string.IsNullOrWhiteSpace(signedRequest) || signedRequest.Length > MaxLength) { refusal = "malformed"; return false; }
        var parts = signedRequest.Split('.');
        if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0) { refusal = "malformed"; return false; }

        byte[] signature, body;
        try { signature = Base64Url(parts[0]); body = Base64Url(parts[1]); }
        catch (FormatException) { refusal = "malformed"; return false; }

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(appSecret), Encoding.ASCII.GetBytes(parts[1])); // signs the payload exactly as received (still encoded)
        if (!CryptographicOperations.FixedTimeEquals(signature, expected)) { refusal = "bad-signature"; return false; }

        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { refusal = "malformed"; return false; }
            if (!root.TryGetProperty("algorithm", out var algorithm) || algorithm.ValueKind != JsonValueKind.String
                || !string.Equals(algorithm.GetString(), Algorithm, StringComparison.OrdinalIgnoreCase)) { refusal = "bad-algorithm"; return false; }
            var userId = root.TryGetProperty("user_id", out var user)
                ? user.ValueKind == JsonValueKind.String ? user.GetString() : user.ValueKind == JsonValueKind.Number ? user.GetRawText() : null
                : null;
            if (string.IsNullOrWhiteSpace(userId) || userId.Length > Core.Accounts.SocialAccount.PlatformUserIdLength || !userId.All(char.IsAsciiLetterOrDigit))
            { refusal = "no-user"; return false; }
            DateTimeOffset? issued = root.TryGetProperty("issued_at", out var at) && at.ValueKind == JsonValueKind.Number && at.TryGetInt64(out var seconds)
                ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
            payload = new MetaSignedPayload(userId, issued);
            refusal = null;
            return true;
        }
        catch (Exception e) when (e is JsonException or ArgumentOutOfRangeException) { refusal = "malformed"; return false; }
    }

    /// <summary>Builds one (for tests and for tools that mimic Meta): signs the payload with the secret.</summary>
    public static string Sign(string json, string appSecret)
    {
        var encoded = ToBase64Url(Encoding.UTF8.GetBytes(json));
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(appSecret), Encoding.ASCII.GetBytes(encoded));
        return ToBase64Url(signature) + "." + encoded;
    }

    private static byte[] Base64Url(string text)
    {
        var s = text.Replace('-', '+').Replace('_', '/');
        s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
        return Convert.FromBase64String(s);
    }

    private static string ToBase64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
