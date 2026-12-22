using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Http;

/// <summary>Content (or the gateway) did not answer: the use case could not read the story. Mapped to 503.</summary>
public sealed class StoryUnavailableException(string message) : Exception(message);

/// <summary>
/// Calls other modules through the gateway (<c>Social:ApiBaseUrl</c>), never in process, <b>as the caller</b>: with their
/// access token and tenant. Scoped: one per request. (The same pattern as Seo's gateway.)
/// </summary>
public sealed class SocialGateway(IHttpClientFactory clients, IHttpContextAccessor accessor, ITenantContext tenant, IOptions<SocialOptions> options)
{
    public const string ClientName = "social-gateway";

    public string? TenantId =>
        accessor.HttpContext?.Request.Headers[TenancyNames.Header].ToString() is { Length: > 0 } header ? header : tenant.Tenant?.Id;

    public HttpClient Client()
    {
        var http = clients.CreateClient(ClientName);
        http.BaseAddress = new Uri(options.Value.ApiBaseUrl.TrimEnd('/') + "/");
        if (accessor.HttpContext?.Request.Headers.Authorization.ToString() is { Length: > 0 } authorization)
            http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", authorization);
        if (TenantId is { } tenantId) http.DefaultRequestHeaders.TryAddWithoutValidation(TenancyNames.Header, tenantId);
        return http;
    }
}

/// <summary>
/// A published story as readers get it: <c>GET /api/content/public/{publicId}?culture=</c> (anonymous in Content, so only
/// what is published, never a draft) for the title, the address, the languages and when this version went live, and the
/// rendered page (<c>/render</c>) for its <c>og:image</c>, the lead image the networks show. Without an image the story is
/// still posted; the editor can see there is none.
/// </summary>
public sealed partial class ContentStorySource(SocialGateway gateway, IOptions<SocialOptions> options, ILogger<ContentStorySource> log) : IPublishedStorySource
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Wire(string? PublicId, string? Title, DateTimeOffset PublishedAt, string? Permalink, string? CanonicalPath,
        IReadOnlyList<string>? Languages, string? Language, string? OriginalLanguage);

    public async Task<PublishedStory?> GetAsync(string publicId, string? culture, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(publicId) || publicId.Length > 64) return null;
        var path = $"api/content/public/{Uri.EscapeDataString(publicId)}" + (string.IsNullOrWhiteSpace(culture) ? "" : "?culture=" + Uri.EscapeDataString(culture));
        try
        {
            using var response = await gateway.Client().GetAsync(path, ct);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Forbidden) return null;
            if (!response.IsSuccessStatusCode)
            {
                log.LogWarning("Content answered {Status} for story {Story}", (int)response.StatusCode, publicId);
                throw new StoryUnavailableException("Content did not answer, so the story could not be read. Try again.");
            }
            var wire = await response.Content.ReadFromJsonAsync<Wire>(Json, ct);
            var sitePath = wire?.CanonicalPath ?? wire?.Permalink;
            if (wire?.Title is not { Length: > 0 } title || sitePath is null) return null; // not a story with an address (no URL prefix yet)

            var language = string.IsNullOrWhiteSpace(wire.Language) ? culture ?? "" : wire.Language;
            var image = await LeadImageAsync(publicId, culture, ct);
            return new PublishedStory(wire.PublicId ?? publicId, title, wire.PublishedAt.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
                language, wire.Languages ?? [], sitePath, image, wire.OriginalLanguage ?? "");
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or NotSupportedException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            log.LogWarning("Content could not be read for story {Story}: {Kind}", publicId, e.GetType().Name);
            throw new StoryUnavailableException("Content could not be reached, so the story could not be read. Try again.");
        }
    }

    private async Task<string?> LeadImageAsync(string publicId, string? culture, CancellationToken ct)
    {
        try
        {
            var path = $"api/content/public/{Uri.EscapeDataString(publicId)}/render" + (string.IsNullOrWhiteSpace(culture) ? "" : "?culture=" + Uri.EscapeDataString(culture));
            using var response = await gateway.Client().GetAsync(path, ct);
            if (!response.IsSuccessStatusCode) return null;
            return OgImage(await response.Content.ReadAsStringAsync(ct), options.Value.SiteBaseUrl);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null; // the image is optional
        }
    }

    /// <summary>The page's <c>og:image</c> as a full address (relative ones are made against the site's address); null when it has none.</summary>
    public static string? OgImage(string html, string? siteBase)
    {
        foreach (Match meta in MetaTag().Matches(html))
        {
            var tag = meta.Value;
            if (!Regex.IsMatch(tag, "(property|name)\\s*=\\s*[\"']og:image[\"']", RegexOptions.IgnoreCase)) continue;
            var content = Regex.Match(tag, "content\\s*=\\s*[\"']([^\"']+)[\"']", RegexOptions.IgnoreCase);
            if (!content.Success) continue;
            var value = WebUtility.HtmlDecode(content.Groups[1].Value).Trim();
            // On Linux a path such as "/img/a.jpg" parses as an absolute file:// address, so a leading "/" is never "already absolute".
            if (!value.StartsWith('/') && Uri.TryCreate(value, UriKind.Absolute, out var absolute)) return absolute.Scheme is "http" or "https" ? absolute.AbsoluteUri : null;
            if (Uri.TryCreate(siteBase, UriKind.Absolute, out var root) && Uri.TryCreate(root, value, out var made)) return made.AbsoluteUri;
        }
        return null;
    }

    [GeneratedRegex("<meta\\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex MetaTag();
}

/// <summary>
/// A stand-in for Organization's legal entity, for tests and for development without Organization
/// (<c>Social:LegalEntity:Source=stub</c>): it answers from <c>Social:LegalEntity:StubComplete</c> (default true).
/// </summary>
public sealed class StubLegalEntityStatusReader(IOptions<SocialOptions> options) : ILegalEntityStatusReader
{
    public static readonly string[] RequiredFields =
        ["LegalName", "DisplayName", "RegistrationNumber", "CountryCode", "Address", "Domains", "ResponsiblePerson", "ContactEmail"];

    private static readonly SignerInfo StubSigner = new("Stub Signer", "Head of Development", "رئيس التطوير", "Development", "التطوير", "category");

    public Task<LegalEntityStatus> GetStatusAsync(CancellationToken ct) =>
        Task.FromResult(options.Value.LegalEntity.StubComplete
            ? new LegalEntityStatus(true, [], PrimaryDomain: Uri.TryCreate(options.Value.SiteBaseUrl, UriKind.Absolute, out var site) ? site.Host : null, Signer: StubSigner)
            : new LegalEntityStatus(false, RequiredFields, PlatformAppsMissing: [.. RequiredFields, "Signer"]));
}
