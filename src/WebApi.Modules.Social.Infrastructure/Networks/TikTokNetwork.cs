using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;
using Microsoft.Extensions.Options;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>
/// TikTok as a social network: the post is a video (the caption is the description and the story's link). The provider opens the file through
/// <see cref="IVideoSource"/> and hands the upload to <see cref="ITikTokClient"/>. The credential is the account's refresh token (TikTok may replace it on use).
/// An unaudited client can only post privately: the result says so (<see cref="PublishedItem.ActualPrivacy"/>), exactly like YouTube's private-until-audit.
/// Every address, field and limit here is from documentation, not from a real call.
/// </summary>
public sealed class TikTokNetwork(ITikTokClient client, IVideoSource source, IOptions<SocialOptions> options) : ISocialNetwork
{
    public const string ClientName = "social-tiktok";

    public string Key => SocialNetworkKeys.TikTok;
    public bool RotatesCredential => true;
    public int Limit(bool withImage) => options.Value.TikTok.CaptionLimit;
    public int Measure(string text, string linkUrl) => TeaserText.Count(text + "\n\n" + linkUrl);

    public async Task<NetworkOutcome<ConnectedTarget>> ConnectAsync(ConnectRequest request, CancellationToken ct)
    {
        var user = await client.GetUserAsync(request.Credential, ct);
        return user.Ok
            ? NetworkOutcome<ConnectedTarget>.Success(new ConnectedTarget(user.Value!.OpenId, user.Value.DisplayName))
            : NetworkOutcome<ConnectedTarget>.Fail(user.Error!.Kind, user.Error.Message, user.Error.RetryAfter);
    }

    public async Task<NetworkOutcome<PublishedItem>> PublishAsync(PublishRequest request, CancellationToken ct)
    {
        if (request.Video is not { } video)
            return NetworkOutcome<PublishedItem>.Fail(NetworkErrorKind.Rejected, "A TikTok post is a video: it needs the file to upload.");
        var caption = request.Text + "\n\n" + request.LinkUrl;
        if (TeaserText.Count(caption) > options.Value.TikTok.CaptionLimit)
            return NetworkOutcome<PublishedItem>.Fail(NetworkErrorKind.Rejected, $"The caption is longer than TikTok allows ({options.Value.TikTok.CaptionLimit}).");

        var posted = await client.PostVideoAsync(new TikTokPost(request.Credential, caption, video.Privacy != VideoPrivacy.Public, (offset, token) => source.OpenAsync(video.SourceRef, offset, token), video.Progress), ct);
        if (!posted.Ok) return NetworkOutcome<PublishedItem>.Fail(posted.Error!.Kind, posted.Error.Message, posted.Error.RetryAfter);
        var p = posted.Value!;
        return NetworkOutcome<PublishedItem>.Success(new PublishedItem(p.PostId ?? p.PublishId, p.Url, p.ForcedPrivate ? VideoPrivacy.Private : video.Privacy));
    }

    public Task<NetworkOutcome<bool>> DeleteAsync(DeleteRequest request, CancellationToken ct) =>
        Task.FromResult(NetworkOutcome<bool>.Fail(NetworkErrorKind.Rejected, "TikTok's API cannot delete a post. Delete it in the TikTok app."));
}
