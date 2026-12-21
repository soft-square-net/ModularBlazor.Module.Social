using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Stats;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Stats;

/// <summary>The numbers of one post. A count the network does not give is null (shown as "not given", never as 0).</summary>
public sealed record PostStatsDto(Guid PostId, string StoryId, string Network, string? AccountName, string? ExternalUrl, DateTimeOffset? PostedAt,
    long? Views, long? Likes, long? Shares, long? Comments, int StoredComments, DateTimeOffset? FetchedAt, DateTimeOffset? NextFetchAt,
    int FailedAttempts, string? LastError, bool Unsupported, bool CommentsSupported);

public sealed record NetworkTotalDto(string Network, int Posts, long Views, long Likes, long Shares, long Comments);

/// <summary>A story's posts and their totals. A network that gives no count adds nothing: the totals are of what is known.</summary>
public sealed record StoryStatsDto(string StoryId, int Posts, long Views, long Likes, long Shares, long Comments, DateTimeOffset? OldestFetch,
    IReadOnlyList<NetworkTotalDto> ByNetwork, IReadOnlyList<PostStatsDto> Items);

/// <summary>A comment as stored: the network's display name for the author and the text, nothing else about the person.</summary>
public sealed record CommentDto(Guid Id, Guid PostId, string Network, string ExternalId, string? ParentExternalId, string? AuthorName, string Text, DateTimeOffset PostedAt)
{
    public static CommentDto From(SocialComment c) => new(c.Id, c.PostId, c.Network, c.ExternalId, c.ParentExternalId, c.AuthorName, c.Text, c.PostedAt);
}

public sealed record CommentPage(IReadOnlyList<CommentDto> Items, int Total, int Page, int PageSize);

public sealed record GetStoryStatsQuery(string StoryId) : IQuery<Result<StoryStatsDto>>;

public sealed class GetStoryStatsHandler(IReadRepository<SocialPost> posts, IReadRepository<SocialMetric> metrics, IReadRepository<SocialComment> comments,
    IReadRepository<SocialAccount> accounts, SocialNetworks networks) : IQueryHandler<GetStoryStatsQuery, Result<StoryStatsDto>>
{
    public async ValueTask<Result<StoryStatsDto>> Handle(GetStoryStatsQuery query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query.StoryId)) return Result<StoryStatsDto>.Invalid(new ValidationError("A story id is needed."));
        var found = (await posts.ListAsync(new PostsOfStorySpec(query.StoryId), ct)).Where(p => p.State == SocialPostState.Posted).ToList();
        var rows = (await metrics.ListAsync(new MetricsOfPostsSpec(found.Select(p => p.Id).ToList()), ct)).ToDictionary(m => m.PostId);
        var names = (await accounts.ListAsync(ct)).ToDictionary(a => a.Id, a => a.DisplayName);

        var items = new List<PostStatsDto>();
        foreach (var p in found.OrderByDescending(p => p.PostedAt))
        {
            rows.TryGetValue(p.Id, out var m);
            items.Add(PostStatsView.Make(p, m, names.GetValueOrDefault(p.AccountId), await comments.CountAsync(new CommentsOfPostSpec(p.Id), ct), networks));
        }
        var byNetwork = items.GroupBy(i => i.Network).Select(g => new NetworkTotalDto(g.Key, g.Count(), g.Sum(i => i.Views ?? 0), g.Sum(i => i.Likes ?? 0), g.Sum(i => i.Shares ?? 0), g.Sum(i => i.Comments ?? 0))).ToList();
        var fetched = items.Where(i => i.FetchedAt is not null).Select(i => i.FetchedAt!.Value).ToList();
        return new StoryStatsDto(query.StoryId, items.Count, byNetwork.Sum(n => n.Views), byNetwork.Sum(n => n.Likes), byNetwork.Sum(n => n.Shares), byNetwork.Sum(n => n.Comments),
            fetched.Count == 0 ? null : fetched.Min(), byNetwork, items);
    }
}

internal static class PostStatsView
{
    public static PostStatsDto Make(SocialPost p, SocialMetric? m, string? account, int stored, SocialNetworks networks) =>
        new(p.Id, p.StoryId, p.Network, account, p.ExternalUrl, p.PostedAt, m?.Views, m?.Likes, m?.Shares, m?.Comments, stored, m?.FetchedAt, m?.NextFetchAt,
            m?.FailedAttempts ?? 0, m?.LastError, m?.Unsupported ?? !(networks.Get(p.Network)?.SupportsStats ?? false), networks.Get(p.Network)?.SupportsComments ?? false);
}

public sealed record GetPostStatsQuery(Guid PostId) : IQuery<Result<PostStatsDto>>;

public sealed class GetPostStatsHandler(IReadRepository<SocialPost> posts, IReadRepository<SocialMetric> metrics, IReadRepository<SocialComment> comments,
    IReadRepository<SocialAccount> accounts, SocialNetworks networks) : IQueryHandler<GetPostStatsQuery, Result<PostStatsDto>>
{
    public async ValueTask<Result<PostStatsDto>> Handle(GetPostStatsQuery query, CancellationToken ct)
    {
        var post = await posts.FirstOrDefaultAsync(new PostByIdSpec(query.PostId), ct);
        if (post is null) return Result<PostStatsDto>.NotFound("No such post.");
        var account = await accounts.FirstOrDefaultAsync(new AccountByIdSpec(post.AccountId), ct);
        return PostStatsView.Make(post, await metrics.FirstOrDefaultAsync(new MetricByPostSpec(post.Id), ct), account?.DisplayName,
            await comments.CountAsync(new CommentsOfPostSpec(post.Id), ct), networks);
    }
}

/// <summary>Asks for the post to be read again at the poller's next pass (the poller does the call, so the budget and the backoff still apply).</summary>
public sealed record RefreshStatsCommand(Guid PostId) : ICommand<Result<PostStatsDto>>;

public sealed class RefreshStatsHandler(IRepository<SocialPost> posts, IRepository<SocialMetric> metrics, IReadRepository<SocialComment> comments,
    IRepository<SocialAccount> accounts, SocialNetworks networks, IAccessScopes access, TimeProvider clock) : ICommandHandler<RefreshStatsCommand, Result<PostStatsDto>>
{
    public async ValueTask<Result<PostStatsDto>> Handle(RefreshStatsCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 }) return Result<PostStatsDto>.Unauthorized("Sign in first.");
        var post = await posts.FirstOrDefaultAsync(new PostByIdSpec(command.PostId), ct);
        if (post is null) return Result<PostStatsDto>.NotFound("No such post.");
        if (post.State != SocialPostState.Posted || post.ExternalId is null) return Result<PostStatsDto>.Conflict("Only a post that is on the network has numbers.");
        if (!(networks.Get(post.Network)?.SupportsStats ?? false)) return Result<PostStatsDto>.Conflict("This network gives no numbers for a post.");
        var metric = await metrics.FirstOrDefaultAsync(new MetricByPostSpec(post.Id), ct);
        if (metric is null) { metric = SocialMetric.Start(post.Id, post.Network, clock.GetUtcNow()); await metrics.AddAsync(metric, ct); }
        else { metric.RefreshNow(clock.GetUtcNow()); await metrics.UpdateAsync(metric, ct); }
        var account = await accounts.FirstOrDefaultAsync(new AccountByIdSpec(post.AccountId), ct);
        return PostStatsView.Make(post, metric, account?.DisplayName, await comments.CountAsync(new CommentsOfPostSpec(post.Id), ct), networks);
    }
}

public sealed record ListCommentsQuery(Guid PostId, int Page = 1, int PageSize = 20) : IQuery<Result<CommentPage>>;

public sealed class ListCommentsHandler(IReadRepository<SocialPost> posts, IReadRepository<SocialComment> comments, IOptions<SocialOptions> options)
    : IQueryHandler<ListCommentsQuery, Result<CommentPage>>
{
    public async ValueTask<Result<CommentPage>> Handle(ListCommentsQuery query, CancellationToken ct)
    {
        var max = options.Value.MaxPageSize;
        if (query.Page < 1 || query.PageSize < 1 || query.PageSize > max) return Result<CommentPage>.Invalid(new ValidationError($"page is 1 or more, pageSize is 1 to {max}."));
        if (await posts.FirstOrDefaultAsync(new PostByIdSpec(query.PostId), ct) is null) return Result<CommentPage>.NotFound("No such post.");
        var total = await comments.CountAsync(new CommentsOfPostSpec(query.PostId), ct);
        var page = await comments.ListAsync(new CommentsOfPostSpec(query.PostId, (query.Page - 1) * query.PageSize, query.PageSize), ct);
        return new CommentPage(page.Select(CommentDto.From).ToList(), total, query.Page, query.PageSize);
    }
}

/// <summary>Deletes the comments stored for a post (a person's request, for example a privacy request); the numbers and the post stay.</summary>
public sealed record PurgeCommentsCommand(Guid PostId) : ICommand<Result<int>>;

public sealed class PurgeCommentsHandler(IRepository<SocialPost> posts, CommentPurger purger, IAccessScopes access) : ICommandHandler<PurgeCommentsCommand, Result<int>>
{
    public async ValueTask<Result<int>> Handle(PurgeCommentsCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<int>.Unauthorized("Sign in first.");
        var post = await posts.FirstOrDefaultAsync(new PostByIdSpec(command.PostId), ct);
        if (post is null) return Result<int>.NotFound("No such post.");
        return await purger.PurgeAsync(post, "deleted on request", stopReading: false, ct);
    }
}
