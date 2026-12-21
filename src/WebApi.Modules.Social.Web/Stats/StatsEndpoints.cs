using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Stats;

namespace soft.square.net.WebApi.Modules.Social.Web.Stats;

/// <summary>GET /stats?storyId=: the totals of a story and the numbers of each of its posts.</summary>
public sealed class GetStoryStats : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder stats) =>
        stats.MapGet("/", HandleAsync)
            .RequirePermission(SocialPermissions.StatsRead)
            .WithName("Social_GetStoryStats")
            .WithSummary("The numbers of a story's posts, with totals.");

    private static async Task<Results<Ok<StoryStatsDto>, ProblemHttpResult>> HandleAsync(string storyId, ISender sender, CancellationToken ct) =>
        (await sender.Send(new GetStoryStatsQuery(storyId), ct)).ToOkResult();
}

/// <summary>GET /stats/posts/{postId}: the numbers of one post.</summary>
public sealed class GetPostStats : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder stats) =>
        stats.MapGet("/posts/{postId:guid}", HandleAsync)
            .RequirePermission(SocialPermissions.StatsRead)
            .WithName("Social_GetPostStats")
            .WithSummary("The numbers of one post.");

    private static async Task<Results<Ok<PostStatsDto>, ProblemHttpResult>> HandleAsync(Guid postId, ISender sender, CancellationToken ct) =>
        (await sender.Send(new GetPostStatsQuery(postId), ct)).ToOkResult();
}

/// <summary>POST /stats/posts/{postId}/refresh: ask for a new read at the poller's next pass.</summary>
public sealed class RefreshPostStats : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder stats) =>
        stats.MapPost("/posts/{postId:guid}/refresh", HandleAsync)
            .RequirePermission(SocialPermissions.Publish)
            .WithName("Social_RefreshPostStats")
            .WithSummary("Read the numbers of a post again soon.");

    private static async Task<Results<Ok<PostStatsDto>, ProblemHttpResult>> HandleAsync(Guid postId, ISender sender, CancellationToken ct) =>
        (await sender.Send(new RefreshStatsCommand(postId), ct)).ToOkResult();
}

/// <summary>GET /stats/posts/{postId}/comments: one page of the comments read back, newest first. Read only.</summary>
public sealed class ListPostComments : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder stats) =>
        stats.MapGet("/posts/{postId:guid}/comments", HandleAsync)
            .RequirePermission(SocialPermissions.CommentsRead)
            .WithName("Social_ListPostComments")
            .WithSummary("One page of a post's comments.");

    private static async Task<Results<Ok<CommentPage>, ProblemHttpResult>> HandleAsync(Guid postId, ISender sender, CancellationToken ct, int page = 1, int pageSize = 20) =>
        (await sender.Send(new ListCommentsQuery(postId, page, pageSize), ct)).ToOkResult();
}

/// <summary>DELETE /stats/posts/{postId}/comments: delete the stored comments of a post.</summary>
public sealed class PurgePostComments : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder stats) =>
        stats.MapDelete("/posts/{postId:guid}/comments", HandleAsync)
            .RequirePermission(SocialPermissions.CommentsRead, SocialPermissions.Publish)
            .WithName("Social_PurgePostComments")
            .WithSummary("Delete the stored comments of a post.");

    private static async Task<Results<Ok<int>, ProblemHttpResult>> HandleAsync(Guid postId, ISender sender, CancellationToken ct) =>
        (await sender.Send(new PurgeCommentsCommand(postId), ct)).ToOkResult();
}
