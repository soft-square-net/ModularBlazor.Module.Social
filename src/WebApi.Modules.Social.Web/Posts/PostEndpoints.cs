using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Posts;

namespace soft.square.net.WebApi.Modules.Social.Web.Posts;

/// <summary>GET /teaser?storyId=&amp;culture=: the editable teaser of a published story, with the networks' limits.</summary>
public sealed class PreviewTeaser : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder app) =>
        app.MapGet("/", HandleAsync)
            .RequirePermission(SocialPermissions.Publish)
            .WithName("Social_PreviewTeaser")
            .WithSummary("The teaser (title, link, lead image) of a published story, to edit before posting.");

    private static async Task<Results<Ok<TeaserDto>, ProblemHttpResult>> HandleAsync(string storyId, ISender sender, CancellationToken ct, string? culture = null) =>
        (await sender.Send(new PreviewTeaserQuery(storyId, culture), ct)).ToOkResult();
}

/// <summary>GET /posts: one page of the history, newest first.</summary>
public sealed class List : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder posts) =>
        posts.MapGet("/", HandleAsync)
            .RequirePermission(SocialPermissions.Publish, SocialPermissions.AnalyticsRead)
            .WithName("Social_ListPosts")
            .WithSummary("One page of the posts sent, newest first.");

    private static async Task<Results<Ok<PostPage>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct,
        int page = 1, int pageSize = 20, string? network = null, string? state = null, string? storyId = null) =>
        (await sender.Send(new ListPostsQuery(page, pageSize, network, state, storyId), ct)).ToOkResult();
}

/// <summary>POST /posts: post now. Asking again for the same story version, network and account returns the first post without sending.</summary>
public sealed class PostNow : IEndpoint
{
    public sealed record PostNowRequest(string StoryId, string? Culture, Guid AccountId, string Text, bool IncludeImage = true);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder posts) =>
        posts.MapPost("/", HandleAsync)
            .RequirePermission(SocialPermissions.Publish)
            .WithName("Social_PostNow")
            .WithSummary("Send the (edited) teaser of a published story to one account now.");

    private static async Task<Results<Ok<PostDto>, ProblemHttpResult>> HandleAsync(PostNowRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new PostNowCommand(request.StoryId, request.Culture, request.AccountId, request.Text, request.IncludeImage), ct)).ToOkResult();
}

/// <summary>DELETE /posts/{id}: take a posted story down on the network.</summary>
public sealed class Delete : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder posts) =>
        posts.MapDelete("/{id:guid}", HandleAsync)
            .RequirePermission(SocialPermissions.Publish)
            .WithName("Social_DeletePost")
            .WithSummary("Delete a post on the network.");

    private static async Task<Results<Ok<PostDto>, ProblemHttpResult>> HandleAsync(Guid id, ISender sender, CancellationToken ct) =>
        (await sender.Send(new DeletePostCommand(id), ct)).ToOkResult();
}
