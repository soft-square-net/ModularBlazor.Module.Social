using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;
using Microsoft.Extensions.Options;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>
/// Instagram as a social network: an image post whose caption is the teaser and the story's link (a link in a caption is not clickable, but it is shown). The image
/// must be a public https address on an allowed host (Meta fetches it itself). The provider holds no state; <see cref="IInstagramClient"/> does the two-step publish.
/// The credential is the linked Page's token, the target the Instagram account's id. Instagram has no way to delete a post through the API.
/// </summary>
public sealed class InstagramNetwork(IInstagramClient client, IOptions<SocialOptions> options) : ISocialNetwork
{
    /// <summary>A caption's limit (unverified: check Meta's pages).</summary>
    public const int CaptionLimit = 2200;

    public string Key => SocialNetworkKeys.Instagram;

    public int Limit(bool withImage) => CaptionLimit;

    public int Measure(string text, string linkUrl) => TeaserText.Count(text) + (string.IsNullOrEmpty(linkUrl) ? 0 : 2 + TeaserText.Count(linkUrl));

    public async Task<NetworkOutcome<ConnectedTarget>> ConnectAsync(ConnectRequest request, CancellationToken ct) =>
        await client.GetAccountAsync(request.Credential, request.Target, ct);

    public async Task<NetworkOutcome<PublishedItem>> PublishAsync(PublishRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.ImageUrl))
            return NetworkOutcome<PublishedItem>.Fail(NetworkErrorKind.Rejected, "An Instagram post needs an image, and this story has none.");
        if (!ImageAllowed(request.ImageUrl))
            return NetworkOutcome<PublishedItem>.Fail(NetworkErrorKind.Rejected, "The image must be a public https address on this site (or a host the settings allow): Instagram fetches it itself.");
        var caption = string.IsNullOrWhiteSpace(request.LinkUrl) ? request.Text : request.Text + "\n\n" + request.LinkUrl;
        if (TeaserText.Count(caption) > CaptionLimit)
            return NetworkOutcome<PublishedItem>.Fail(NetworkErrorKind.Rejected, $"The caption is longer than Instagram allows ({CaptionLimit}).");
        return await client.PublishImageAsync(request.Credential, request.Target, request.ImageUrl, caption, ct);
    }

    public Task<NetworkOutcome<bool>> DeleteAsync(DeleteRequest request, CancellationToken ct) =>
        Task.FromResult(NetworkOutcome<bool>.Fail(NetworkErrorKind.Rejected, "Instagram does not let apps delete a post. Delete it in the Instagram app."));

    public bool SupportsStats => true;
    public bool SupportsComments => true;
    public Task<NetworkOutcome<PostStats>> ReadStatsAsync(StatsRequest request, CancellationToken ct) => client.GetStatsAsync(request.Credential, request.ExternalId, ct);
    public Task<NetworkOutcome<CommentBatch>> ReadCommentsAsync(CommentsRequest request, CancellationToken ct) =>
        client.ListCommentsAsync(request.Credential, request.ExternalId, request.Cursor, request.Max, ct);

    public string? CannotPostReason(string? imageUrl) =>
        string.IsNullOrWhiteSpace(imageUrl) ? "an Instagram post needs an image and the story has none"
        : !ImageAllowed(imageUrl) ? "the story's image is not a public https address on an allowed host" : null;

    /// <summary>https only, no credentials in the address, and a host from the settings (else the site's and the API's).</summary>
    public bool ImageAllowed(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo)) return false;
        var o = options.Value;
        var hosts = o.Instagram.ImageHosts.Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (hosts.Count == 0)
            foreach (var b in new[] { o.SiteBaseUrl, o.ApiBaseUrl })
                if (Uri.TryCreate(b, UriKind.Absolute, out var u)) hosts.Add(u.Host);
        return hosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);
    }
}
