using soft.square.net.WebApi.Modules.Social.Core.Legal;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Legal;

/// <summary>The addresses to paste into a network's app registration: the public pages, Meta's two callbacks and TikTok's webhook.</summary>
public sealed record LegalUrlsDto(string PrivacyUrl, string TermsUrl, string DataDeletionUrl, string MetaDeletionCallbackUrl, string MetaDeauthorizeCallbackUrl, string TikTokWebhookUrl);

/// <summary>Builds them from the same base the public pages use (<c>Social:Legal:BaseUrl</c>, else https and the primary domain); never a half-built address.</summary>
public static class LegalUrls
{
    /// <summary>Null when there is no usable base: no configured address and no valid primary domain.</summary>
    public static LegalUrlsDto? Build(string? configuredBaseUrl, string? primaryDomain)
    {
        var configured = configuredBaseUrl?.Trim().TrimEnd('/');
        string root;
        if (!string.IsNullOrEmpty(configured))
        {
            if (!Uri.TryCreate(configured, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Query.Length > 0 || uri.Fragment.Length > 0) return null;
            root = configured;
        }
        else if (LegalSnapshot.Domain(primaryDomain) is { } domain) root = "https://" + domain;
        else return null;

        var legal = root + "/api/social/" + LegalPagesService.Prefix;
        return new LegalUrlsDto(legal + "/privacy", legal + "/terms", legal + "/data-deletion", legal + "/meta/data-deletion", legal + "/meta/deauthorize", legal + "/tiktok/webhook");
    }
}
