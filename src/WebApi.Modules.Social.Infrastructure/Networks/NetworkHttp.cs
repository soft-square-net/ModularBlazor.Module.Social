using System.Text.Json;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>What a call came back with: the status and the body as JSON (null when it was not JSON), never the URL.</summary>
internal readonly record struct NetworkReply(int Status, JsonDocument? Json, TimeSpan? RetryAfter)
{
    public bool IsSuccess => Status is >= 200 and < 300;
}

internal static class NetworkHttp
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>Sends the request and reads the body. Throws nothing for an HTTP error status; a connection failure or timeout is <see cref="NetworkDown"/>.</summary>
    public static async Task<NetworkReply> SendAsync(HttpClient http, HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            using var response = await http.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            JsonDocument? json = null;
            try { json = JsonDocument.Parse(body); } catch (JsonException) { }
            TimeSpan? retry = response.Headers.RetryAfter?.Delta;
            return new NetworkReply((int)response.StatusCode, json, retry);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException && !ct.IsCancellationRequested)
        {
            // The message of these can hold the request address (and so a token in it): say nothing of it.
            throw new NetworkDown();
        }
    }

    public static string? String(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()
        : e is { ValueKind: JsonValueKind.Object } n && n.TryGetProperty(name, out var num) && num.ValueKind == JsonValueKind.Number ? num.GetRawText() : null;

    public static JsonElement? Child(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) ? v : null;
}

/// <summary>The network could not be reached (no response). Carries nothing of the request.</summary>
internal sealed class NetworkDown : Exception;
