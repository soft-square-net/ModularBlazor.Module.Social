using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Posts;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Videos;

/// <summary>The integration events the module announces about videos (other modules subscribe to them).</summary>
public static class VideoEvents
{
    /// <summary>A video is on YouTube. The data is <see cref="VideoAnnouncement"/>.</summary>
    public const string Published = "social.video-published.v1";
}

/// <summary>
/// What another module needs to show a video. No token, no session address. <see cref="Embeddable"/> is false for a private
/// video; <see cref="Reason"/> then says why (<c>private-until-audit</c>: YouTube kept it private because the platform's API project
/// is not audited yet; <c>private</c>: it was asked to be private).
/// </summary>
public sealed record VideoAnnouncement(Guid PostId, string StoryId, string Culture, string VideoId, string Title, string WatchUrl, string EmbedUrl,
    string Html, string Privacy, bool Embeddable, string? Reason);

/// <summary>The same as <see cref="VideoAnnouncement"/>, as the read route returns it.</summary>
public sealed record EmbedDto(Guid PostId, string StoryId, string Culture, string VideoId, string Title, string WatchUrl, string EmbedUrl, string Html,
    string Privacy, bool Embeddable, string? Reason);

public static class VideoViews
{
    /// <summary>The message when the description (with the link) is too long for the network, else null. YouTube counts UTF-8 bytes; TikTok characters.</summary>
    public static string? TooLong(string network, string text, SocialOptions o) => network == SocialNetworkKeys.TikTok
        ? (Core.Text.TeaserText.Count(text) > o.TikTok.CaptionLimit ? $"The caption is too long: TikTok takes {o.TikTok.CaptionLimit} characters with the link. Shorten it." : null)
        : (PostVideo.DescriptionSize(text) > PostVideo.DescriptionBytes ? $"The description is too long: YouTube takes {PostVideo.DescriptionBytes} bytes with the link. Shorten it." : null);

    public static bool Embeddable(PostVideo video) => video.ActualPrivacy is VideoPrivacy.Public or VideoPrivacy.Unlisted;

    public static string? Reason(PostVideo video) =>
        Embeddable(video) ? null : video.PrivateUntilAudit ? "private-until-audit" : "private";

    public static VideoAnnouncement Announcement(SocialPost post, PostVideo video, YouTubeOptions o)
    {
        var id = video.VideoId!;
        return new VideoAnnouncement(post.Id, post.StoryId, post.Culture, id, video.Title, YouTubeEmbed.WatchUrl(id), YouTubeEmbed.EmbedUrl(id, o.EmbedHost),
            YouTubeEmbed.Snippet(id, video.Title, o.EmbedHost), (video.ActualPrivacy ?? video.Privacy).ToString().ToLowerInvariant(), Embeddable(video), Reason(video));
    }

    /// <summary>The embed of a video that is on YouTube and whose post was not deleted; null otherwise.</summary>
    public static EmbedDto? Embed(SocialPost post, PostVideo? video, YouTubeOptions o)
    {
        if (post.Network != SocialNetworkKeys.YouTube || video?.VideoId is null || post.State != SocialPostState.Posted) return null;
        var a = Announcement(post, video, o);
        return new EmbedDto(a.PostId, a.StoryId, a.Culture, a.VideoId, a.Title, a.WatchUrl, a.EmbedUrl, a.Html, a.Privacy, a.Embeddable, a.Reason);
    }

    /// <summary>Whether a file may be read from this address: its host is in <c>SourceHosts</c>, or (empty list) is the site's or the API's.</summary>
    public static bool SourceAllowed(string sourceRef, SocialOptions o)
    {
        if (!Uri.TryCreate(sourceRef, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return false;
        var hosts = o.YouTube.SourceHosts.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (hosts.Count == 0)
            foreach (var own in new[] { o.SiteBaseUrl, o.ApiBaseUrl })
                if (Uri.TryCreate(own, UriKind.Absolute, out var u)) hosts.Add(u.Host);
        return hosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);
    }

    public static bool TryPrivacy(string? text, out VideoPrivacy privacy) => Enum.TryParse(text, true, out privacy) && Enum.IsDefined(privacy);
}
