using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Posts;

/// <summary>Builds the editable teaser of a published story: its title (right-to-left safe), its address and lead image, and the limits.</summary>
public sealed record PreviewTeaserQuery(string StoryId, string? Culture) : IQuery<Result<TeaserDto>>;

public sealed class PreviewTeaserHandler(IPublishedStorySource stories, SocialNetworks networks, IOptions<SocialOptions> options)
    : IQueryHandler<PreviewTeaserQuery, Result<TeaserDto>>
{
    public async ValueTask<Result<TeaserDto>> Handle(PreviewTeaserQuery query, CancellationToken ct)
    {
        var story = await stories.GetAsync(query.StoryId, query.Culture, ct);
        if (story is null) return Result<TeaserDto>.NotFound("That story is not published.");
        var link = StoryLinks.Absolute(options.Value.SiteBaseUrl, story.Path);
        if (link is null) return Result<TeaserDto>.Conflict("The site's public address is not set (the setting Social:SiteBaseUrl), so the story's link cannot be made.");

        var text = TeaserText.FromTitle(story.Title);
        var limits = SocialNetworkKeys.All.Select(networks.Get).OfType<ISocialNetwork>()
            .Select(n => new NetworkLimit(n.Key, n.Limit(story.ImageUrl is not null), n.Measure(text, StoryLinks.Tagged(link, n.Key, options.Value)), n.Measure("", StoryLinks.Tagged(link, n.Key, options.Value)), n.Key == SocialNetworkKeys.X ? options.Value.X.CostPerPostUsd : null)).ToList();
        // Content lists the translations only; the picker also needs the story's own language, to switch back to it.
        var languages = story.Languages.Prepend(story.OriginalLanguage).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new TeaserDto(story.PublicId, story.Culture, languages, story.Title, text, link, story.ImageUrl, story.Revision, limits);
    }
}

public static class StoryLinks
{
    /// <summary>The link with the UTM tags of the settings (source = the network); unchanged when UTM is off.</summary>
    public static string Tagged(string link, string network, SocialOptions options) =>
        options.Utm.Enabled ? Utm.Add(link, network, options.Utm.Medium, options.Utm.Campaign) : link;

    /// <summary>The story's full address: the site's public address plus its path; null when the base is not a full http(s) address.</summary>
    public static string? Absolute(string? siteBase, string path)
    {
        if (!Uri.TryCreate(siteBase?.Trim(), UriKind.Absolute, out var root) || root.Scheme is not ("http" or "https")) return null;
        return new Uri(root, path.StartsWith('/') ? path : "/" + path).AbsoluteUri;
    }
}

/// <summary>
/// "Post now": sends the (edited) teaser of a published story to one account. The story, its address and its lead image are
/// read again from Content here, as readers get them; only the text comes from the caller. One post per story version,
/// network and account: asking again returns the first one without sending (or retries it when it failed).
/// </summary>
public sealed record PostNowCommand(string StoryId, string? Culture, Guid AccountId, string Text, bool IncludeImage = true) : ICommand<Result<PostDto>>;

public sealed class PostNowHandler(IPublishedStorySource stories, SocialNetworks networks, PostSender sender, IRepository<SocialAccount> accounts,
    IRepository<SocialPost> posts, IAccessScopes access, IOptions<SocialOptions> options, TimeProvider clock)
    : ICommandHandler<PostNowCommand, Result<PostDto>>
{
    public async ValueTask<Result<PostDto>> Handle(PostNowCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<PostDto>.Unauthorized("Sign in first.");
        if (string.IsNullOrWhiteSpace(command.Text)) return Result<PostDto>.Invalid(new ValidationError("The post needs its text."));

        var account = await accounts.FirstOrDefaultAsync(new AccountByIdSpec(command.AccountId), ct);
        if (account is null) return Result<PostDto>.NotFound("No such account.");
        // Not "forbidden": the caller may not know the account exists, but they hold social.publish, so say what is wrong.
        if (!account.MayPost(me)) return Result<PostDto>.Forbidden("You may not post to this account.");
        if (!account.CanPublish) return Result<PostDto>.Conflict("This account is not connected: connect it again first.");
        if (SocialNetworkKeys.IsVideo(account.Network)) return Result<PostDto>.Invalid(new ValidationError("A YouTube or TikTok account takes a video: make a video draft on the Videos page."));
        var provider = networks.Get(account.Network);
        if (provider is null) return Result<PostDto>.Conflict($"The network '{account.Network}' is not available.");

        var story = await stories.GetAsync(command.StoryId, command.Culture, ct);
        if (story is null) return Result<PostDto>.NotFound("That story is not published.");
        var link = StoryLinks.Absolute(options.Value.SiteBaseUrl, story.Path);
        if (link is null) return Result<PostDto>.Conflict("The site's public address is not set (the setting Social:SiteBaseUrl).");
        link = StoryLinks.Tagged(link, account.Network, options.Value);
        var image = command.IncludeImage ? story.ImageUrl : null;

        var text = command.Text.Trim();
        var used = provider.Measure(text, link);
        var limit = provider.Limit(image is not null);
        if (used > limit)
            return Result<PostDto>.Invalid(new ValidationError($"The text is too long for {account.Network}: {used} of {limit} characters. Shorten it."));

        var actedBy = access.ActorId;
        var key = SocialPost.KeyOf(story.PublicId, story.Revision, account.Network, account.Id);
        var post = await posts.FirstOrDefaultAsync(new PostByKeySpec(key), ct);
        if (post is not null)
        {
            switch (post.State)
            {
                case SocialPostState.Posted or SocialPostState.Deleted:
                    return PostDto.From(post, account.DisplayName, alreadySent: true);
                case SocialPostState.Posting:
                    return Result<PostDto>.Conflict("This story is being sent to this account right now. If that was interrupted, check the network before sending it again.");
                default:
                    post.Retry(text, link, image, me, actedBy);
                    await posts.UpdateAsync(post, ct);
                    break;
            }
        }
        else
        {
            post = SocialPost.Begin(story.PublicId, story.Revision, story.Culture, account.Network, account.Id, text, link, image, me, actedBy, clock.GetUtcNow());
            try { await posts.AddAsync(post, ct); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // The unique key is the guard: a second click or another replica won it a moment ago, so it is that one's post.
                // (Anything else that failed to save is thrown again.)
                if (await posts.AnyAsync(new PostByKeySpec(key), ct)) return Result<PostDto>.Conflict("This story is being sent to this account right now.");
                throw;
            }
        }

        return await sender.SendAsync(post, account, provider, ct);
    }
}

/// <summary>Takes a posted story down on the network and marks it deleted.</summary>
public sealed record DeletePostCommand(Guid Id) : ICommand<Result<PostDto>>;

public sealed class DeletePostHandler(IRepository<SocialPost> posts, IRepository<SocialAccount> accounts, SocialNetworks networks, SocialSecrets secrets,
    AuditTrail audit, IAccessScopes access, TimeProvider clock, Stats.CommentPurger purger, Accounts.AccountCredentials credentials) : ICommandHandler<DeletePostCommand, Result<PostDto>>
{
    public async ValueTask<Result<PostDto>> Handle(DeletePostCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<PostDto>.Unauthorized("Sign in first.");
        var post = await posts.FirstOrDefaultAsync(new PostByIdSpec(command.Id), ct);
        if (post is null) return Result<PostDto>.NotFound("No such post.");
        if (post.State != SocialPostState.Posted || post.ExternalId is null) return Result<PostDto>.Conflict("Only a posted post can be deleted.");

        var account = await accounts.FirstOrDefaultAsync(new AccountByIdSpec(post.AccountId), ct);
        if (account is null || !account.CanPublish) return Result<PostDto>.Conflict("The account is not connected, so the post cannot be deleted from here. Delete it on the network.");
        if (!account.MayPost(me)) return Result<PostDto>.Forbidden("You may not post to this account.");
        var provider = networks.Get(post.Network);
        if (provider is null) return Result<PostDto>.Conflict($"The network '{post.Network}' is not available.");

        await using var lease = await credentials.LockAsync(account, provider.RotatesCredential, ct);
        if (lease is null) return Result<PostDto>.Conflict("Another call on this account is still running; try again in a moment.");
        var token = await secrets.RevealTokenAsync(account.Id, account.SecretRef!, ct);
        var outcome = await provider.DeleteAsync(new DeleteRequest(token, account.ExternalId, post.ExternalId), ct);
        await credentials.SaveRotatedAsync(account, ct);
        if (!outcome.Ok) return outcome.Error!.ToResult<PostDto>();

        post.MarkDeleted(clock.GetUtcNow());
        await posts.UpdateAsync(post, ct);
        await audit.RecordAsync(AuditActions.PostDeleted, account.Id, post.Id, $"{post.Network}: story {post.StoryId}", ct);
        await purger.PurgeAsync(post, "the post was taken down", stopReading: true, ct); // the comments belong to a post that is gone
        return PostDto.From(post, account.DisplayName);
    }
}

public sealed record ListPostsQuery(int Page = 1, int PageSize = 20, string? Network = null, string? State = null, string? StoryId = null)
    : IQuery<Result<PostPage>>;

public sealed class ListPostsHandler(IReadRepository<SocialPost> posts, IReadRepository<SocialAccount> accounts, IOptions<SocialOptions> options)
    : IQueryHandler<ListPostsQuery, Result<PostPage>>
{
    public async ValueTask<Result<PostPage>> Handle(ListPostsQuery query, CancellationToken ct)
    {
        var max = options.Value.MaxPageSize;
        if (query.Page < 1 || query.PageSize < 1 || query.PageSize > max)
            return Result<PostPage>.Invalid(new ValidationError($"page is 1 or more, pageSize is 1 to {max}."));
        SocialPostState? state = null;
        if (query.State is { Length: > 0 } s)
        {
            if (!Enum.TryParse<SocialPostState>(s, true, out var parsed)) return Result<PostPage>.Invalid(new ValidationError($"Unknown state '{s}'."));
            state = parsed;
        }

        var spec = new PostsPageSpec(query.Page, query.PageSize, query.Network, state, query.StoryId);
        var items = await posts.ListAsync(spec, ct);
        var total = await posts.CountAsync(spec, ct);
        var names = (await accounts.ListAsync(new AccountsListSpec(), ct)).ToDictionary(a => a.Id, a => a.DisplayName);
        return new PostPage([.. items.Select(p => PostDto.From(p, names.GetValueOrDefault(p.AccountId)))], query.Page, query.PageSize, total);
    }
}
