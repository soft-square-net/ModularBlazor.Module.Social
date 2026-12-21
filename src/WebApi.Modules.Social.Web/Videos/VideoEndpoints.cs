using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Videos;

namespace soft.square.net.WebApi.Modules.Social.Web.Videos;

/// <summary>The body of a video draft, for create and update.</summary>
public sealed record VideoRequest(string StoryId, string? Culture, Guid AccountId, string Title, string Description, IReadOnlyList<string>? Tags,
    string? Privacy, bool MadeForKids, string SourceRef, string? CategoryId = null, string? Language = null, Guid? UnitId = null)
{
    internal VideoInput ToInput() => new(StoryId, Culture, AccountId, Title, Description, Tags, Privacy, MadeForKids, SourceRef, CategoryId, Language, UnitId);
}

/// <summary>POST /videos: a draft for a YouTube video of a published story. Nothing is uploaded; the draft is submitted, approved and sent like any post.</summary>
public sealed class CreateVideoDraft : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder videos) =>
        videos.MapPost("/", HandleAsync)
            .RequirePermission(SocialPermissions.Publish)
            .WithName("Social_CreateVideoDraft")
            .WithSummary("Make a draft for a YouTube video.");

    private static async Task<Results<Ok<VideoDto>, ProblemHttpResult>> HandleAsync(VideoRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new CreateVideoDraftCommand(request.ToInput()), ct)).ToOkResult();
}

/// <summary>GET /videos: one page of the video posts, newest first.</summary>
public sealed class ListVideos : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder videos) =>
        videos.MapGet("/", HandleAsync)
            .RequirePermission(SocialPermissions.Publish, SocialPermissions.AnalyticsRead)
            .WithName("Social_ListVideos")
            .WithSummary("One page of the video posts.");

    private static async Task<Results<Ok<VideoPage>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct, int page = 1, int pageSize = 20) =>
        (await sender.Send(new ListVideosQuery(page, pageSize), ct)).ToOkResult();
}

/// <summary>PUT /videos/{postId}: change a video draft. Whatever was approved goes back to a draft.</summary>
public sealed class UpdateVideo : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder videos) =>
        videos.MapPut("/{postId:guid}", HandleAsync)
            .RequirePermission(SocialPermissions.Publish)
            .WithName("Social_UpdateVideo")
            .WithSummary("Change a video draft.");

    private static async Task<Results<Ok<VideoDto>, ProblemHttpResult>> HandleAsync(Guid postId, VideoRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new UpdateVideoCommand(postId, request.ToInput()), ct)).ToOkResult();
}

/// <summary>GET /videos/{postId}: a video post with its upload progress, its privacy, and its embed once it is on YouTube.</summary>
public sealed class GetVideo : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder videos) =>
        videos.MapGet("/{postId:guid}", HandleAsync)
            .RequirePermission(SocialPermissions.Publish, SocialPermissions.AnalyticsRead)
            .WithName("Social_GetVideo")
            .WithSummary("One video post.");

    private static async Task<Results<Ok<VideoDto>, ProblemHttpResult>> HandleAsync(Guid postId, ISender sender, CancellationToken ct) =>
        (await sender.Send(new GetVideoQuery(postId), ct)).ToOkResult();
}

/// <summary>GET /videos/embeds?storyId=: the embed address and snippet of a story's videos that are on YouTube (for other modules to show).</summary>
public sealed class ListEmbeds : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder videos) =>
        videos.MapGet("/embeds", HandleAsync)
            .RequirePermission(SocialPermissions.EmbedsRead, SocialPermissions.Publish, SocialPermissions.AnalyticsRead)
            .WithName("Social_ListEmbeds")
            .WithSummary("The embeds of a story's YouTube videos.");

    private static async Task<Results<Ok<IReadOnlyList<EmbedDto>>, ProblemHttpResult>> HandleAsync(string storyId, ISender sender, CancellationToken ct) =>
        (await sender.Send(new ListEmbedsQuery(storyId), ct)).ToOkResult();
}
