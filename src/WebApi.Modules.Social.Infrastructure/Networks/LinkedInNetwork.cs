using System.Text;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>
/// LinkedIn as a social network: a post on an organization Page the connected member administers, with the story's link as an article card. The credential is the
/// member's refresh token, the target the organization's id. Numbers and comments are not read (marked unsupported: they need other products and permissions).
/// Every address, field and limit here is from documentation, not from a real call.
/// </summary>
public sealed class LinkedInNetwork(ILinkedInClient client) : ISocialNetwork
{
    public const string ClientName = "social-linkedin";
    /// <summary>A post's text limit (unverified: check LinkedIn's pages).</summary>
    public const int TextLimit = 3000;

    public string Key => SocialNetworkKeys.LinkedIn;
    public int Limit(bool withImage) => TextLimit;
    /// <summary>The link is the card, not part of the text.</summary>
    public int Measure(string text, string linkUrl) => TeaserText.Count(text);

    public async Task<NetworkOutcome<ConnectedTarget>> ConnectAsync(ConnectRequest request, CancellationToken ct)
    {
        var listed = await client.ListOrganizationsAsync(request.Credential, ct);
        if (!listed.Ok) return NetworkOutcome<ConnectedTarget>.Fail(listed.Error!.Kind, listed.Error.Message, listed.Error.RetryAfter);
        var org = listed.Value!.FirstOrDefault(o => o.Id == request.Target);
        return org is null
            ? NetworkOutcome<ConnectedTarget>.Fail(NetworkErrorKind.Rejected, "The member does not administer that LinkedIn Page.")
            : NetworkOutcome<ConnectedTarget>.Success(new ConnectedTarget(org.Id, org.Name));
    }

    public async Task<NetworkOutcome<PublishedItem>> PublishAsync(PublishRequest request, CancellationToken ct)
    {
        if (TeaserText.Count(request.Text) > TextLimit)
            return NetworkOutcome<PublishedItem>.Fail(NetworkErrorKind.Rejected, $"The post is longer than LinkedIn allows ({TextLimit}).");
        var first = request.Text.Split('\n', 2)[0].Trim();
        var title = first.Length == 0 ? request.LinkUrl : first.Length > 200 ? first[..200] : first;
        var posted = await client.PostAsync(request.Credential, request.Target, Escape(request.Text), request.LinkUrl, title, ct);
        if (!posted.Ok) return NetworkOutcome<PublishedItem>.Fail(posted.Error!.Kind, posted.Error.Message, posted.Error.RetryAfter);
        return NetworkOutcome<PublishedItem>.Success(new PublishedItem(posted.Value!, $"https://www.linkedin.com/feed/update/{Uri.EscapeDataString(posted.Value!)}/"));
    }

    public Task<NetworkOutcome<bool>> DeleteAsync(DeleteRequest request, CancellationToken ct) => client.DeleteAsync(request.Credential, request.ExternalId, ct);

    /// <summary>
    /// LinkedIn reads a post's text as "little text" in which these characters mean something (mentions, hashtags, templates): each is escaped with a backslash,
    /// so a teaser can never mention anyone or open a template (unverified list).
    /// </summary>
    public static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            if ("\\|{}@[]()<>#*_~".Contains(c)) sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }
}
