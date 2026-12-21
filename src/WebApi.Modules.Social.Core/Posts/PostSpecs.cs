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
    public PostsPageSpec(int page, int pageSize, string? network = null, SocialPostState? state = null, string? storyId = null)
    {
        if (network is not null) Query.Where(p => p.Network == network);
        if (state is { } s) Query.Where(p => p.State == s);
        if (storyId is not null) Query.Where(p => p.StoryId == storyId);
        Query.OrderByDescending(p => p.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).AsNoTracking();
    }
}
