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

/// <summary>POST /posts/{id}/send: send a draft (or a scheduled, failed or cancelled post) now, with its text as it is or as edited.</summary>
public sealed class Send : IEndpoint
{
    public sealed record SendRequest(string? Text);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder posts) =>
        posts.MapPost("/{id:guid}/send", HandleAsync)
            .RequirePermission(SocialPermissions.Publish)
            .WithName("Social_SendPost")
            .WithSummary("Send a draft now.");

    private static async Task<Results<Ok<PostDto>, ProblemHttpResult>> HandleAsync(Guid id, SendRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new SendPostCommand(id, request.Text), ct)).ToOkResult();
}

/// <summary>POST /posts/{id}/schedule: send it later; the scheduler sends it when it is due.</summary>
public sealed class Schedule : IEndpoint
{
    public sealed record ScheduleRequest(DateTimeOffset DueAt, string? Text);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder posts) =>
        posts.MapPost("/{id:guid}/schedule", HandleAsync)
            .RequirePermission(SocialPermissions.Publish)
            .WithName("Social_SchedulePost")
            .WithSummary("Send a draft later, at a chosen time.");

    private static async Task<Results<Ok<PostDto>, ProblemHttpResult>> HandleAsync(Guid id, ScheduleRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new SchedulePostCommand(id, request.DueAt, request.Text), ct)).ToOkResult();
}

/// <summary>POST /posts/{id}/cancel: stop a draft, scheduled or failed post.</summary>
public sealed class Cancel : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder posts) =>
        posts.MapPost("/{id:guid}/cancel", HandleAsync)
            .RequirePermission(SocialPermissions.Publish)
            .WithName("Social_CancelPost")
            .WithSummary("Cancel a draft or a scheduled post.");

    private static async Task<Results<Ok<PostDto>, ProblemHttpResult>> HandleAsync(Guid id, ISender sender, CancellationToken ct) =>
        (await sender.Send(new CancelPostCommand(id), ct)).ToOkResult();
}

/// <summary>POST /posts/{id}/submit: put a draft that needs approval to an approver (a rule that needs approval does it by itself).</summary>
public sealed class Submit : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder posts) =>
        posts.MapPost("/{id:guid}/submit", HandleAsync)
            .RequirePermission(SocialPermissions.Publish)
            .WithName("Social_SubmitPost")
            .WithSummary("Submit a draft for approval.");

    private static async Task<Results<Ok<PostDto>, ProblemHttpResult>> HandleAsync(Guid id, ISender sender, CancellationToken ct) =>
        (await sender.Send(new UseCases.Approval.SubmitPostCommand(id), ct)).ToOkResult();
}
