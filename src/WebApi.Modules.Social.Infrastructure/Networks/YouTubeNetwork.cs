using System.Text;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Networks;

/// <summary>
/// YouTube as a social network: the post is a video. The provider holds no state: it opens the file through
/// <see cref="IVideoSource"/>, hands the upload to <see cref="IYouTubeClient"/> (the only code that talks to Google), and turns the
/// answer into the module's <see cref="PublishedItem"/>. The credential is the channel's <em>refresh</em> token.
/// </summary>
public sealed class YouTubeNetwork(IYouTubeClient client, IVideoSource source) : ISocialNetwork
{
    public const string ClientName = "social-youtube";
    public const string SourceClientName = "social-video-source";

    public string Key => SocialNetworkKeys.YouTube;

    /// <summary>YouTube's description limit is 5,000 bytes (unverified: check it on Google's pages).</summary>
    public int Limit(bool withImage) => PostVideo.DescriptionBytes;

    /// <summary>The description as YouTube counts it: UTF-8 bytes of the text and the link under it.</summary>
    public int Measure(string text, string linkUrl) => Encoding.UTF8.GetByteCount(text + "\n\n" + linkUrl);

    public async Task<NetworkOutcome<ConnectedTarget>> ConnectAsync(ConnectRequest request, CancellationToken ct)
    {
        var channel = await client.GetChannelAsync(request.Credential, ct);
        return channel.Ok
            ? NetworkOutcome<ConnectedTarget>.Success(new ConnectedTarget(channel.Value!.Id, channel.Value.Title))
            : NetworkOutcome<ConnectedTarget>.Fail(channel.Error!.Kind, channel.Error.Message, channel.Error.RetryAfter);
    }

    public async Task<NetworkOutcome<PublishedItem>> PublishAsync(PublishRequest request, CancellationToken ct)
    {
        if (request.Video is not { } video)
            return NetworkOutcome<PublishedItem>.Fail(NetworkErrorKind.Rejected, "A YouTube post is a video: it needs the file to upload.");

        var upload = new YouTubeUpload(request.Credential, video, request.Text + "\n\n" + request.LinkUrl, (offset, token) => source.OpenAsync(video.SourceRef, offset, token));
        var uploaded = await client.UploadAsync(upload, ct);
        if (!uploaded.Ok) return NetworkOutcome<PublishedItem>.Fail(uploaded.Error!.Kind, uploaded.Error.Message, uploaded.Error.RetryAfter);
        var id = uploaded.Value!.VideoId;
        return NetworkOutcome<PublishedItem>.Success(new PublishedItem(id, YouTubeEmbed.WatchUrl(id), uploaded.Value.Privacy));
    }

    public Task<NetworkOutcome<bool>> DeleteAsync(DeleteRequest request, CancellationToken ct) => client.DeleteAsync(request.Credential, request.ExternalId, ct);

    public bool SupportsStats => true;
    public bool SupportsComments => true;
    public Task<NetworkOutcome<PostStats>> ReadStatsAsync(StatsRequest request, CancellationToken ct) => client.GetStatsAsync(request.Credential, request.ExternalId, ct);
    public Task<NetworkOutcome<CommentBatch>> ReadCommentsAsync(CommentsRequest request, CancellationToken ct) => client.ListCommentsAsync(request.Credential, request.ExternalId, request.Cursor, request.Max, ct);
}
