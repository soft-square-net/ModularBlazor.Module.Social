using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;
using Microsoft.Extensions.Options;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>
/// X as a social network: the post is the teaser text with the story's link. The provider holds no state: it hands the post to <see cref="IXClient"/> (the only
/// code that talks to X) and, when <c>Social:X:AttachImage</c> is on, opens the lead image through <see cref="IVideoSource"/> (allowed hosts only). All of X's
/// length rules live in <see cref="XTextCounter"/>. The credential is the account's refresh token, which X replaces on every use (see <see cref="CredentialRotation"/>).
/// </summary>
public sealed class XNetwork(IXClient client, IVideoSource images, IOptions<SocialOptions> options) : ISocialNetwork
{
    public const string ClientName = "social-x";

    public string Key => SocialNetworkKeys.X;

    public bool RotatesCredential => true;

    public int Limit(bool withImage) => XTextCounter.Limit;

    public int Measure(string text, string linkUrl) => XTextCounter.Measure(text, linkUrl);

    public async Task<NetworkOutcome<ConnectedTarget>> ConnectAsync(ConnectRequest request, CancellationToken ct)
    {
        var me = await client.GetMeAsync(request.Credential, ct);
        return me.Ok
            ? NetworkOutcome<ConnectedTarget>.Success(new ConnectedTarget(me.Value!.Id, "@" + me.Value.Username))
            : NetworkOutcome<ConnectedTarget>.Fail(me.Error!.Kind, me.Error.Message, me.Error.RetryAfter);
    }

    public async Task<NetworkOutcome<PublishedItem>> PublishAsync(PublishRequest request, CancellationToken ct)
    {
        var body = string.IsNullOrWhiteSpace(request.LinkUrl) ? request.Text : request.Text + "\n" + request.LinkUrl;
        if (XTextCounter.Count(body) > XTextCounter.Limit)
            return NetworkOutcome<PublishedItem>.Fail(NetworkErrorKind.Rejected, $"The post is longer than X allows ({XTextCounter.Count(body)} of {XTextCounter.Limit}; emoji and CJK count double).");

        var o = options.Value.X;
        Func<CancellationToken, Task<NetworkOutcome<VideoFile>>>? image = null;
        if (o.AttachImage && request.ImageUrl is { Length: > 0 } url)
            image = async token =>
            {
                var opened = await images.OpenAsync(url, 0, token);
                if (!opened.Ok) return opened;
                if (opened.Value!.Length > o.MaxImageMegabytes * 1024L * 1024L)
                {
                    await opened.Value.DisposeAsync();
                    return NetworkOutcome<VideoFile>.Fail(NetworkErrorKind.Rejected, $"The image is bigger than {o.MaxImageMegabytes} MB, which X takes.");
                }
                return opened;
            };

        var posted = await client.PostAsync(new XPost(request.Credential, body, image), ct);
        if (!posted.Ok) return NetworkOutcome<PublishedItem>.Fail(posted.Error!.Kind, posted.Error.Message, posted.Error.RetryAfter);
        return NetworkOutcome<PublishedItem>.Success(new PublishedItem(posted.Value!, $"https://x.com/i/status/{posted.Value}"));
    }

    public Task<NetworkOutcome<bool>> DeleteAsync(DeleteRequest request, CancellationToken ct) => client.DeleteAsync(request.Credential, request.ExternalId, ct);

    public bool SupportsStats => true;
    public Task<NetworkOutcome<PostStats>> ReadStatsAsync(StatsRequest request, CancellationToken ct) => client.GetStatsAsync(request.Credential, request.ExternalId, ct);
    // Comments (replies) need a paid search of the conversation: not read.
}
