namespace soft.square.net.WebApi.Modules.Social.Core.Posts;

public sealed class PostByIdSpec : SingleResultSpecification<SocialPost>
{
    public PostByIdSpec(Guid id) => Query.Where(p => p.Id == id);
}

/// <summary>The post with this idempotency key (tracked), if the story version was already sent to the account.</summary>
public sealed class PostByKeySpec : SingleResultSpecification<SocialPost>
{
    public PostByKeySpec(string key) => Query.Where(p => p.IdempotencyKey == key);
}

/// <summary>One page of posts, newest first, untracked; filters are optional. Count with the same spec for the total.</summary>
public sealed class PostsPageSpec : Specification<SocialPost>
{
    public PostsPageSpec(int page, int pageSize, string? network = null, SocialPostState? state = null, string? storyId = null, IReadOnlyCollection<string>? networks = null)
    {
        if (networks is not null) Query.Where(p => networks.Contains(p.Network));
        if (network is not null) Query.Where(p => p.Network == network);
        if (state is { } s) Query.Where(p => p.State == s);
        if (storyId is not null) Query.Where(p => p.StoryId == storyId);
        Query.OrderByDescending(p => p.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).AsNoTracking();
    }
}

/// <summary>Every post of a story (tracked), for the story events.</summary>
public sealed class PostsOfStorySpec : Specification<SocialPost>
{
    public PostsOfStorySpec(string storyId) => Query.Where(p => p.StoryId == storyId);
}

/// <summary>Posts that are on the network and were sent since a time (untracked), for the stats poller.</summary>
public sealed class PostedSinceSpec : Specification<SocialPost>
{
    public PostedSinceSpec(DateTimeOffset since) =>
        Query.Where(p => p.State == SocialPostState.Posted && p.PostedAt != null && p.PostedAt >= since && p.ExternalId != null).OrderByDescending(p => p.PostedAt).AsNoTracking();
}

/// <summary>Scheduled posts that are due, and whose lease is free or has run out (tracked, oldest due first).</summary>
public sealed class DuePostsSpec : Specification<SocialPost>
{
    public DuePostsSpec(DateTimeOffset now, int take) =>
        Query.Where(p => p.State == SocialPostState.Scheduled && p.DueAt != null && p.DueAt <= now && (p.LeaseUntil == null || p.LeaseUntil <= now))
            .OrderBy(p => p.DueAt).Take(take);
}
