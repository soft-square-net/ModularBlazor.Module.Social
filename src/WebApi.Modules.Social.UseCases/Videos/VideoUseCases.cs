using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;
using soft.square.net.WebApi.Modules.Social.UseCases.Posts;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Videos;

/// <summary>A video post with everything the Videos page shows. Never a token, never the upload session's address.</summary>
public sealed record VideoDto(Guid PostId, string StoryId, string Culture, Guid AccountId, string? AccountName, string State, string Title, string Description,
    string LinkUrl, IReadOnlyList<string> Tags, string Privacy, bool MadeForKids, string CategoryId, string? Language, string SourceRef, Guid? UnitId,
    long BytesUploaded, long TotalBytes, string? VideoId, string? ActualPrivacy, bool PrivateUntilAudit, bool ApiProjectAudited, string? WatchUrl,
    EmbedDto? Embed, bool RequiresApproval, string? Error, DateTimeOffset? DueAt, string? RejectionReason, DateTimeOffset CreatedAt, string Network = SocialNetworkKeys.YouTube)
{
    public static VideoDto From(SocialPost p, PostVideo v, SocialOptions o, string? accountName)
    {
        var youtube = p.Network == SocialNetworkKeys.YouTube;
        return new(p.Id, p.StoryId, p.Culture, p.AccountId, accountName, p.State.ToString(), v.Title, p.Text, p.LinkUrl, v.Tags, v.Privacy.ToString().ToLowerInvariant(),
            v.MadeForKids, v.CategoryId, v.Language, v.SourceRef, p.UnitId, v.BytesUploaded, v.TotalBytes, v.VideoId, v.ActualPrivacy?.ToString().ToLowerInvariant(),
            v.PrivateUntilAudit, youtube ? o.YouTube.ApiProjectAudited : o.TikTok.Audited, youtube ? (v.VideoId is null ? null : YouTubeEmbed.WatchUrl(v.VideoId)) : p.ExternalUrl,
            VideoViews.Embed(p, v, o.YouTube), p.RequiresApproval, p.Error, p.DueAt, p.RejectionReason, p.CreatedAt, p.Network);
    }
}

public sealed record VideoInput(string StoryId, string? Culture, Guid AccountId, string Title, string Description, IReadOnlyList<string>? Tags, string? Privacy,
    bool MadeForKids, string SourceRef, string? CategoryId = null, string? Language = null, Guid? UnitId = null);

/// <summary>
/// A draft for a YouTube video of a published story. Nothing is uploaded: the draft goes through the same steps as every post
/// (submit for approval, approve, send now or schedule, cancel). The description is the post's text plus the story's link.
/// </summary>
public sealed record CreateVideoDraftCommand(VideoInput Input) : ICommand<Result<VideoDto>>;

public sealed class CreateVideoDraftHandler(IPublishedStorySource stories, IRepository<SocialAccount> accounts, IRepository<SocialPost> posts, IRepository<PostVideo> videos,
    AuditTrail audit, IAccessScopes access, IOptions<SocialOptions> options, TimeProvider clock) : ICommandHandler<CreateVideoDraftCommand, Result<VideoDto>>
{
    public async ValueTask<Result<VideoDto>> Handle(CreateVideoDraftCommand command, CancellationToken ct)
    {
        var i = command.Input;
        var o = options.Value;
        if (access.UserId is not { Length: > 0 } me) return Result<VideoDto>.Unauthorized("Sign in first.");
        var account = await accounts.FirstOrDefaultAsync(new AccountByIdSpec(i.AccountId), ct);
        if (account is null) return Result<VideoDto>.NotFound("No such account.");
        if (!SocialNetworkKeys.IsVideo(account.Network)) return Result<VideoDto>.Invalid(new ValidationError("A video goes to a YouTube or TikTok account."));
        if (!account.MayPost(me)) return Result<VideoDto>.Forbidden("You may not post to this account.");
        if (!account.CanPublish) return Result<VideoDto>.Conflict("This account is not connected: connect it again first.");

        var description = i.Description?.Trim() ?? "";
        if (description.Length == 0) return Result<VideoDto>.Invalid(new ValidationError("The video needs a description."));
        if (!VideoViews.SourceAllowed(i.SourceRef, o))
            return Result<VideoDto>.Invalid(new ValidationError("The file must be at an address of this site (or of a host the settings allow)."));
        var tiktok = account.Network == SocialNetworkKeys.TikTok;
        var privacyText = string.IsNullOrWhiteSpace(i.Privacy) ? (tiktok ? o.TikTok.DefaultPrivacy : o.YouTube.DefaultPrivacy) : i.Privacy;
        if (!VideoViews.TryPrivacy(privacyText, out var privacy)) return Result<VideoDto>.Invalid(new ValidationError("The privacy is private, unlisted or public."));

        var story = await stories.GetAsync(i.StoryId, i.Culture, ct);
        if (story is null) return Result<VideoDto>.NotFound("That story is not published.");
        var link = StoryLinks.Absolute(o.SiteBaseUrl, story.Path);
        if (link is null) return Result<VideoDto>.Conflict("The site's public address is not set (the setting Social:SiteBaseUrl).");
        link = StoryLinks.Tagged(link, account.Network, o);
        var tooLong = VideoViews.TooLong(account.Network, description + "\n\n" + link, o);
        if (tooLong is not null) return Result<VideoDto>.Invalid(new ValidationError(tooLong));

        var yt = o.YouTube;
        var needApproval = tiktok ? o.TikTok.RequiresApproval : yt.RequiresApproval;
        var authorApproves = tiktok ? o.TikTok.AuthorMayApprove : yt.AuthorMayApprove;
        SocialPost post;
        PostVideo video;
        try
        {
            post = SocialPost.VideoDraft(story.PublicId, story.Culture, account.Id, description, link, me, access.ActorId, clock.GetUtcNow(), needApproval, authorApproves, i.UnitId, account.Network);
            video = PostVideo.Create(post.Id, i.SourceRef, i.Title, i.Tags, privacy, i.MadeForKids, i.CategoryId ?? yt.CategoryId, i.Language ?? story.Culture);
        }
        catch (DomainException e) { return Result<VideoDto>.Invalid(new ValidationError(e.Message)); }

        // The video first: a row without its post is inert, a post without its video would be a draft that cannot be sent.
        await videos.AddAsync(video, ct);
        await posts.AddAsync(post, ct);
        await audit.RecordAsync(AuditActions.VideoDrafted, account.Id, post.Id, $"story {post.StoryId}: '{video.Title}' ({video.Privacy})", ct);
        return VideoDto.From(post, video, o, account.DisplayName);
    }
}

/// <summary>Changes a video draft (any field). Whatever was approved or scheduled is taken back to a draft: a changed video needs a new approval.</summary>
public sealed record UpdateVideoCommand(Guid PostId, VideoInput Input) : ICommand<Result<VideoDto>>;

public sealed class UpdateVideoHandler(DraftGuard guard, IRepository<PostVideo> videos, IRepository<SocialPost> posts, AuditTrail audit, IOptions<SocialOptions> options)
    : ICommandHandler<UpdateVideoCommand, Result<VideoDto>>
{
    public async ValueTask<Result<VideoDto>> Handle(UpdateVideoCommand command, CancellationToken ct)
    {
        var i = command.Input;
        var o = options.Value;
        var loaded = await guard.LoadAsync(command.PostId, forSending: false, ct);
        if (!loaded.IsSuccess) return loaded.As<VideoDto>();
        var (post, account, _, _) = loaded.Value;
        if (!SocialNetworkKeys.IsVideo(post.Network)) return Result<VideoDto>.Invalid(new ValidationError("This is not a video post."));
        if (post.State == SocialPostState.PendingApproval) return Result<VideoDto>.Conflict("The post is waiting for approval: wait for the decision, or cancel it.");
        if (post.State is SocialPostState.Posted or SocialPostState.Posting or SocialPostState.Deleted) return Result<VideoDto>.Conflict("The video is on YouTube or being sent: it cannot be changed here.");

        var video = await videos.FirstOrDefaultAsync(new VideoByPostSpec(post.Id), ct);
        if (video is null) return Result<VideoDto>.NotFound("This post has no video.");
        var description = i.Description?.Trim() ?? "";
        if (description.Length == 0) return Result<VideoDto>.Invalid(new ValidationError("The video needs a description."));
        if (!VideoViews.SourceAllowed(i.SourceRef, o)) return Result<VideoDto>.Invalid(new ValidationError("The file must be at an address of this site (or of a host the settings allow)."));
        if (!VideoViews.TryPrivacy(i.Privacy ?? video.Privacy.ToString(), out var privacy)) return Result<VideoDto>.Invalid(new ValidationError("The privacy is private, unlisted or public."));
        var tooLong = VideoViews.TooLong(post.Network, description + "\n\n" + post.LinkUrl, o);
        if (tooLong is not null) return Result<VideoDto>.Invalid(new ValidationError(tooLong));

        var before = video.Signature;
        var textChanged = !string.Equals(description, post.Text, StringComparison.Ordinal);
        try
        {
            video.Update(i.SourceRef, i.Title, i.Tags, privacy, i.MadeForKids, i.CategoryId ?? video.CategoryId, i.Language ?? video.Language);
            if (textChanged) post.Edit(description);
            else if (video.Signature != before) post.ContentChanged();
        }
        catch (DomainException e) { return Result<VideoDto>.Invalid(new ValidationError(e.Message)); }

        await videos.UpdateAsync(video, ct);
        await posts.UpdateAsync(post, ct);
        await audit.RecordAsync(AuditActions.VideoChanged, account.Id, post.Id, $"story {post.StoryId}: '{video.Title}' ({video.Privacy})", ct);
        return VideoDto.From(post, video, o, account.DisplayName);
    }
}

public sealed record GetVideoQuery(Guid PostId) : IQuery<Result<VideoDto>>;

public sealed class GetVideoHandler(IReadRepository<SocialPost> posts, IReadRepository<PostVideo> videos, IReadRepository<SocialAccount> accounts, IOptions<SocialOptions> options)
    : IQueryHandler<GetVideoQuery, Result<VideoDto>>
{
    public async ValueTask<Result<VideoDto>> Handle(GetVideoQuery query, CancellationToken ct)
    {
        var post = await posts.FirstOrDefaultAsync(new PostByIdSpec(query.PostId), ct);
        var video = post is null ? null : await videos.FirstOrDefaultAsync(new VideoByPostSpec(post.Id), ct);
        if (post is null || video is null) return Result<VideoDto>.NotFound("No such video.");
        var account = await accounts.FirstOrDefaultAsync(new AccountByIdSpec(post.AccountId), ct);
        return VideoDto.From(post, video, options.Value, account?.DisplayName);
    }
}

public sealed record VideoPage(IReadOnlyList<VideoDto> Items, int Page, int PageSize, int Total);

/// <summary>One page of the video posts, newest first.</summary>
public sealed record ListVideosQuery(int Page = 1, int PageSize = 20) : IQuery<Result<VideoPage>>;

public sealed class ListVideosHandler(IReadRepository<SocialPost> posts, IReadRepository<PostVideo> videos, IReadRepository<SocialAccount> accounts, IOptions<SocialOptions> options)
    : IQueryHandler<ListVideosQuery, Result<VideoPage>>
{
    public async ValueTask<Result<VideoPage>> Handle(ListVideosQuery query, CancellationToken ct)
    {
        var max = options.Value.MaxPageSize;
        if (query.Page < 1 || query.PageSize < 1 || query.PageSize > max) return Result<VideoPage>.Invalid(new ValidationError($"page is 1 or more, pageSize is 1 to {max}."));
        var spec = new PostsPageSpec(query.Page, query.PageSize, networks: [SocialNetworkKeys.YouTube, SocialNetworkKeys.TikTok]);
        var items = await posts.ListAsync(spec, ct);
        var total = await posts.CountAsync(spec, ct);
        var byId = (items.Count == 0 ? [] : await videos.ListAsync(new VideosOfPostsSpec([.. items.Select(p => p.Id)]), ct)).ToDictionary(v => v.Id);
        var names = (await accounts.ListAsync(new AccountsListSpec(), ct)).ToDictionary(a => a.Id, a => a.DisplayName);
        var dtos = items.Where(p => byId.ContainsKey(p.Id)).Select(p => VideoDto.From(p, byId[p.Id], options.Value, names.GetValueOrDefault(p.AccountId))).ToList();
        return new VideoPage(dtos, query.Page, query.PageSize, total);
    }
}

/// <summary>The embeds of a story's videos that are on YouTube (what another module reads to show them).</summary>
public sealed record ListEmbedsQuery(string StoryId) : IQuery<Result<IReadOnlyList<EmbedDto>>>;

public sealed class ListEmbedsHandler(IReadRepository<SocialPost> posts, IReadRepository<PostVideo> videos, IOptions<SocialOptions> options)
    : IQueryHandler<ListEmbedsQuery, Result<IReadOnlyList<EmbedDto>>>
{
    public async ValueTask<Result<IReadOnlyList<EmbedDto>>> Handle(ListEmbedsQuery query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query.StoryId)) return Result<IReadOnlyList<EmbedDto>>.Invalid(new ValidationError("A story id is needed."));
        var ofStory = (await posts.ListAsync(new PostsOfStorySpec(query.StoryId.Trim()), ct)).Where(p => p.Network == SocialNetworkKeys.YouTube && p.State == SocialPostState.Posted).ToList();
        var found = ofStory.Count == 0 ? [] : await videos.ListAsync(new VideosOfPostsSpec([.. ofStory.Select(p => p.Id)]), ct);
        var byId = found.ToDictionary(v => v.Id);
        var list = ofStory.OrderBy(p => p.PostedAt).Select(p => VideoViews.Embed(p, byId.GetValueOrDefault(p.Id), options.Value.YouTube)).OfType<EmbedDto>().ToList();
        return Result<IReadOnlyList<EmbedDto>>.Success(list);
    }
}
