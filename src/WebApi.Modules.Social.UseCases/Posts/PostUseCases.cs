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
            .Select(n => new NetworkLimit(n.Key, n.Limit(story.ImageUrl is not null), n.Measure(text, link), n.Measure("", link))).ToList();
        return new TeaserDto(story.PublicId, story.Culture, story.Languages, story.Title, text, link, story.ImageUrl, story.Revision, limits);
    }
}

public static class StoryLinks
{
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

public sealed class PostNowHandler(IPublishedStorySource stories, SocialNetworks networks, SocialSecrets secrets, IRepository<SocialAccount> accounts,
    IRepository<SocialPost> posts, AuditTrail audit, IAccessScopes access, IOptions<SocialOptions> options, TimeProvider clock)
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
        var provider = networks.Get(account.Network);
        if (provider is null) return Result<PostDto>.Conflict($"The network '{account.Network}' is not available.");

        var story = await stories.GetAsync(command.StoryId, command.Culture, ct);
        if (story is null) return Result<PostDto>.NotFound("That story is not published.");
        var link = StoryLinks.Absolute(options.Value.SiteBaseUrl, story.Path);
        if (link is null) return Result<PostDto>.Conflict("The site's public address is not set (the setting Social:SiteBaseUrl).");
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

        return await SendAsync(post, account, provider, ct);
    }

    private async Task<Result<PostDto>> SendAsync(SocialPost post, SocialAccount account, ISocialNetwork provider, CancellationToken ct)
    {
        string token;
        try { token = await secrets.RevealTokenAsync(account.Id, account.SecretRef!, ct); }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // The key ring no longer opens it: the account has to be connected again.
            return await FailAsync(post, account, new NetworkError(NetworkErrorKind.Token, "The stored token cannot be read any more; connect the account again."), ct);
        }

        var outcome = await provider.PublishAsync(new PublishRequest(token, account.ExternalId, post.Text, post.LinkUrl, post.ImageUrl, post.Culture), ct);
        if (!outcome.Ok) return await FailAsync(post, account, outcome.Error!, ct);

        post.MarkPosted(outcome.Value!.ExternalId, outcome.Value.Url, clock.GetUtcNow());
        await posts.UpdateAsync(post, ct);
        await audit.RecordAsync(AuditActions.PostSent, account.Id, post.Id, $"{post.Network}: story {post.StoryId}", ct);
        return PostDto.From(post, account.DisplayName);
    }

    private async Task<Result<PostDto>> FailAsync(SocialPost post, SocialAccount account, NetworkError error, CancellationToken ct)
    {
        post.MarkFailed(error.Message);
        await posts.UpdateAsync(post, ct);
        await audit.RecordAsync(AuditActions.PostFailed, account.Id, post.Id, $"{error.Kind}: {error.Message}", ct);
        if (error.Kind == NetworkErrorKind.Token)
        {
            account.MarkNeedsReconnect(error.Message);
            await accounts.UpdateAsync(account, ct);
            await audit.RecordAsync(AuditActions.AccountNeedsReconnect, account.Id, null, error.Message, ct);
        }
        return PostDto.From(post, account.DisplayName); // saved as failed: the list shows why, and posting again retries it
    }
}

/// <summary>Takes a posted story down on the network and marks it deleted.</summary>
public sealed record DeletePostCommand(Guid Id) : ICommand<Result<PostDto>>;

public sealed class DeletePostHandler(IRepository<SocialPost> posts, IRepository<SocialAccount> accounts, SocialNetworks networks, SocialSecrets secrets,
    AuditTrail audit, IAccessScopes access, TimeProvider clock) : ICommandHandler<DeletePostCommand, Result<PostDto>>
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

        var token = await secrets.RevealTokenAsync(account.Id, account.SecretRef!, ct);
        var outcome = await provider.DeleteAsync(new DeleteRequest(token, account.ExternalId, post.ExternalId), ct);
        if (!outcome.Ok) return outcome.Error!.ToResult<PostDto>();

        post.MarkDeleted(clock.GetUtcNow());
        await posts.UpdateAsync(post, ct);
        await audit.RecordAsync(AuditActions.PostDeleted, account.Id, post.Id, $"{post.Network}: story {post.StoryId}", ct);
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
