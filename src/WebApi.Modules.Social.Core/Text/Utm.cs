using System.Text;

namespace soft.square.net.WebApi.Modules.Social.Core.Text;

/// <summary>UTM tags on the link a post carries. The story's own address stays canonical (Seo keeps the canonical tag).</summary>
public static class Utm
{
    /// <summary>
    /// The link with <c>utm_source</c>, <c>utm_medium</c> and <c>utm_campaign</c> added. A tag the link already has is kept as it
    /// is (the editor's choice wins); a fragment stays last. A value is lowercased and limited to letters, digits, '-' and '_'.
    /// </summary>
    public static string Add(string url, string source, string medium, string campaign)
    {
        var uri = new UriBuilder(url);
        var query = uri.Query.TrimStart('?');
        var have = query.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var extra = new StringBuilder();
        foreach (var (name, value) in new[] { ("utm_source", source), ("utm_medium", medium), ("utm_campaign", campaign) })
        {
            var clean = Clean(value);
            if (clean.Length == 0 || have.Contains(name)) continue;
            extra.Append(extra.Length == 0 && query.Length == 0 ? "" : "&").Append(name).Append('=').Append(clean);
        }
        if (extra.Length == 0) return url;
        uri.Query = query + (query.Length > 0 ? "&" : "") + extra.ToString().TrimStart('&');
        return uri.Uri.AbsoluteUri;
    }

    public static string Clean(string? value) =>
        new((value ?? "").Trim().ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray());
}
