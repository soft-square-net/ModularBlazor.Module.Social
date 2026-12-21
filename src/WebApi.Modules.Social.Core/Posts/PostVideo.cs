using System.Text;
using System.Text.RegularExpressions;

namespace soft.square.net.WebApi.Modules.Social.Core.Posts;

/// <summary>Who may watch a video on YouTube.</summary>
public enum VideoPrivacy
{
    /// <summary>Only the channel's owners. Also what YouTube forces on a video from an API project it has not audited.</summary>
    Private = 0,
    /// <summary>Anyone with the link; not listed.</summary>
    Unlisted = 1,
    Public = 2
}

/// <summary>
/// The video of a YouTube <see cref="SocialPost"/> (one row per post, <see cref="AggregateRoot{TId}.Id"/> is the post's id).
/// The post holds the description (its <c>Text</c>), the story's link and the state (draft, approval, schedule, sent); this holds
/// what only a video has: the file to upload, the title, tags and privacy, how far the resumable upload got, and the result.
/// The upload session address is a secret-like capability and is kept in the vault, never here (<see cref="UploadSessionRef"/>).
/// </summary>
public sealed class PostVideo : AggregateRoot<Guid>, ITenantOwned
{
    public const int TitleLength = 100;
    public const int DescriptionBytes = 5000;
    public const int TagsChars = 500;
    public const int TagChars = 100;
    public const int SourceLength = 2000;
    public const int CategoryLength = 10;
    public const int LanguageLength = 20;
    /// <summary>A YouTube video id is 11 characters; a TikTok post or publish id is longer.</summary>
    public const int VideoIdLength = 80;
    public const int SessionRefLength = 4000;

    private PostVideo() { } // EF Core

    public string TenantId { get; set; } = "";
    /// <summary>The address of the file to upload (a file the platform serves; the provider reads it, the file is never copied here).</summary>
    public string SourceRef { get; private set; } = "";
    public string Title { get; private set; } = "";
    /// <summary>The tags, separated by a line feed (a tag may hold spaces and commas never).</summary>
    public string TagList { get; private set; } = "";
    public VideoPrivacy Privacy { get; private set; }
    /// <summary>YouTube asks every upload whether it is made for children.</summary>
    public bool MadeForKids { get; private set; }
    public string CategoryId { get; private set; } = "25";
    public string? Language { get; private set; }

    /// <summary>The vault reference of the resumable upload's session address; null before the upload starts and after it ends.</summary>
    public string? UploadSessionRef { get; private set; }
    /// <summary>The bytes YouTube has confirmed (where a resumed upload continues).</summary>
    public long BytesUploaded { get; private set; }
    public long TotalBytes { get; private set; }

    public string? VideoId { get; private set; }
    /// <summary>What YouTube says the video's privacy is after the upload.</summary>
    public VideoPrivacy? ActualPrivacy { get; private set; }
    public DateTimeOffset? UploadedAt { get; private set; }
    public int Version { get; private set; }

    /// <summary>What an approver approved besides the text: a change of any of it needs a new approval.</summary>
    public string Signature => string.Join('\u001f', SourceRef, Title, TagList, Privacy, MadeForKids, CategoryId, Language);

    public IReadOnlyList<string> Tags => TagList.Length == 0 ? [] : TagList.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// YouTube kept the video private although a wider privacy was asked for. For an API project that has not passed
    /// YouTube's audit this is expected (and the reason is shown, not hidden): the video becomes visible when its owner
    /// makes it so in YouTube Studio, or after the project is audited.
    /// </summary>
    public bool PrivateUntilAudit => ActualPrivacy is { } actual && actual < Privacy && actual == VideoPrivacy.Private;

    public static PostVideo Create(Guid postId, string sourceRef, string title, IEnumerable<string>? tags, VideoPrivacy privacy, bool madeForKids,
        string? categoryId, string? language)
    {
        var video = new PostVideo { Id = postId };
        video.Set(sourceRef, title, tags, privacy, madeForKids, categoryId, language);
        return video;
    }

    /// <summary>Changes what will be uploaded. Not allowed once the video is on YouTube; a changed file starts the upload again.</summary>
    public void Update(string sourceRef, string title, IEnumerable<string>? tags, VideoPrivacy privacy, bool madeForKids, string? categoryId, string? language)
    {
        if (VideoId is not null) throw new DomainException("The video is on YouTube already.");
        var fileChanged = !string.Equals(sourceRef?.Trim(), SourceRef, StringComparison.Ordinal);
        Set(sourceRef!, title, tags, privacy, madeForKids, categoryId, language);
        if (fileChanged) { UploadSessionRef = null; BytesUploaded = 0; TotalBytes = 0; }
        Version++;
    }

    /// <summary>The resumable upload has a session now (<paramref name="reference"/> is the vault's reference to its address).</summary>
    public string? SessionStarted(string reference, long totalBytes)
    {
        var old = UploadSessionRef;
        UploadSessionRef = reference;
        TotalBytes = totalBytes;
        BytesUploaded = 0;
        Version++;
        return old;
    }

    public void Progress(long bytes)
    {
        if (bytes < 0 || (TotalBytes > 0 && bytes > TotalBytes)) throw new DomainException("The upload's progress is not valid.");
        BytesUploaded = bytes;
        Version++;
    }

    /// <summary>The session address was refused as unknown or expired: the next try starts the upload again. Returns the reference to forget.</summary>
    public string? SessionLost()
    {
        var old = UploadSessionRef;
        UploadSessionRef = null;
        BytesUploaded = 0;
        Version++;
        return old;
    }

    public string? Uploaded(string videoId, VideoPrivacy actual, DateTimeOffset now, bool youtube = true)
    {
        if (youtube ? !YouTubeEmbed.IsVideoId(videoId) : string.IsNullOrWhiteSpace(videoId) || videoId.Length > VideoIdLength)
            throw new DomainException("The network returned something that is not a video id.");
        var old = UploadSessionRef;
        VideoId = videoId;
        ActualPrivacy = actual;
        UploadedAt = now;
        UploadSessionRef = null;
        BytesUploaded = TotalBytes;
        Version++;
        return old;
    }

    private void Set(string sourceRef, string title, IEnumerable<string>? tags, VideoPrivacy privacy, bool madeForKids, string? categoryId, string? language)
    {
        sourceRef = sourceRef?.Trim() ?? "";
        if (sourceRef.Length == 0 || sourceRef.Length > SourceLength || !Uri.TryCreate(sourceRef, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new DomainException("A video needs the full address (http or https) of the file to upload.");
        title = title?.Trim() ?? "";
        if (title.Length == 0) throw new DomainException("A video needs a title.");
        if (title.Length > TitleLength) throw new DomainException($"The title is too long (at most {TitleLength} characters).");
        if (title.Contains('<') || title.Contains('>')) throw new DomainException("The title cannot hold < or >.");
        if (!Enum.IsDefined(privacy)) throw new DomainException("Unknown privacy.");

        var list = (tags ?? []).Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Any(t => t.Contains(',') || t.Contains('\n') || t.Contains('<') || t.Contains('>') || t.Length > TagChars))
            throw new DomainException($"A tag holds no comma, line break, < or >, and has at most {TagChars} characters.");
        var joined = string.Join('\n', list);
        if (list.Sum(t => t.Length) > TagsChars) throw new DomainException($"The tags are too long together (at most {TagsChars} characters).");

        category(categoryId);
        if (language is { Length: > 0 } && (language.Length > LanguageLength || !Regex.IsMatch(language, "^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*$")))
            throw new DomainException("The language is a code like ar or en-GB.");

        SourceRef = sourceRef; Title = title; TagList = joined; Privacy = privacy; MadeForKids = madeForKids;
        CategoryId = string.IsNullOrWhiteSpace(categoryId) ? "25" : categoryId.Trim();
        Language = string.IsNullOrWhiteSpace(language) ? null : language.Trim();

        static void category(string? id)
        {
            if (!string.IsNullOrWhiteSpace(id) && (id.Trim().Length > CategoryLength || !id.Trim().All(char.IsDigit))) throw new DomainException("The category is YouTube's numeric id.");
        }
    }

    /// <summary>The description as YouTube counts it: bytes (UTF-8), 5,000 at most.</summary>
    public static int DescriptionSize(string description) => Encoding.UTF8.GetByteCount(description);
}

public sealed class VideoByPostSpec : SingleResultSpecification<PostVideo>
{
    public VideoByPostSpec(Guid postId) => Query.Where(v => v.Id == postId);
}

/// <summary>The videos of a story's posts (untracked), for the embed reader.</summary>
public sealed class VideosOfPostsSpec : Specification<PostVideo>
{
    public VideosOfPostsSpec(IReadOnlyCollection<Guid> postIds) => Query.Where(v => postIds.Contains(v.Id)).AsNoTracking();
}

/// <summary>What another module needs to show a video: the links and the snippet, and whether it can be shown at all.</summary>
public static partial class YouTubeEmbed
{
    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")]
    private static partial Regex VideoIdPattern();

    public static bool IsVideoId(string? id) => id is not null && VideoIdPattern().IsMatch(id);

    public static string WatchUrl(string videoId) => "https://www.youtube.com/watch?v=" + videoId;

    /// <summary>The player's address on the privacy-enhanced host by default (<c>www.youtube-nocookie.com</c>, a setting).</summary>
    public static string EmbedUrl(string videoId, string host) => $"https://{host.Trim().Trim('/')}/embed/{videoId}";

    /// <summary>The iframe to paste into a page. The title and the id are encoded; only a valid video id gets one.</summary>
    public static string Snippet(string videoId, string title, string host, int width = 560, int height = 315) =>
        $"<iframe width=\"{width}\" height=\"{height}\" src=\"{System.Net.WebUtility.HtmlEncode(EmbedUrl(videoId, host))}\" " +
        $"title=\"{System.Net.WebUtility.HtmlEncode(title)}\" frameborder=\"0\" " +
        "allow=\"accelerometer; autoplay; clipboard-write; encrypted-media; gyroscope; picture-in-picture; web-share\" " +
        "referrerpolicy=\"strict-origin-when-cross-origin\" allowfullscreen></iframe>";
}
