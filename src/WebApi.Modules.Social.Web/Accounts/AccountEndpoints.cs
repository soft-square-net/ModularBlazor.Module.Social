using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;

namespace soft.square.net.WebApi.Modules.Social.Web.Accounts;

/// <summary>GET /readiness: whether Connect may be used (the legal-entity check) and which networks the platform offers.</summary>
public sealed class GetReadiness : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder app) =>
        app.MapGet("/", HandleAsync)
            .RequirePermission(SocialPermissions.SettingsRead, SocialPermissions.AccountsManage, SocialPermissions.Publish)
            .WithName("Social_GetReadiness")
            .WithSummary("Whether accounts may be connected, and which networks are available.");

    private static async Task<Results<Ok<ReadinessDto>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
        (await sender.Send(new GetReadinessQuery(), ct)).ToOkResult();
}

/// <summary>GET /accounts: the tenant's accounts. No token, and no reference to one, is ever in the answer.</summary>
public sealed class List : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapGet("/", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage, SocialPermissions.Publish, SocialPermissions.SettingsRead, SocialPermissions.AnalyticsRead)
            .WithName("Social_ListAccounts")
            .WithSummary("The tenant's connected accounts (a token is never returned).");

    private static async Task<Results<Ok<IReadOnlyList<AccountDto>>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct, bool includeDisconnected = true) =>
        (await sender.Send(new ListAccountsQuery(includeDisconnected), ct)).ToOkResult();
}

/// <summary>POST /accounts/telegram: connect a channel with the bot token (write-only: it is stored protected and never returned).</summary>
public sealed class ConnectTelegram : IEndpoint
{
    public sealed record ConnectTelegramRequest(string BotToken, string ChannelId);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapPost("/telegram", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_ConnectTelegram")
            .WithSummary("Connect a Telegram channel with its bot token.");

    private static async Task<Results<Ok<AccountDto>, ProblemHttpResult>> HandleAsync(ConnectTelegramRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new ConnectTelegramCommand(request.BotToken, request.ChannelId), ct)).ToOkResult();
}

/// <summary>POST /accounts/facebook/start: the address to send the browser to, and the state it will come back with.</summary>
public sealed class StartFacebook : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapPost("/facebook/start", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_StartFacebook")
            .WithSummary("Start the Facebook sign-in (state and PKCE kept on the server).");

    private static async Task<Results<Ok<FacebookStartDto>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
        (await sender.Send(new StartFacebookCommand(), ct)).ToOkResult();
}

/// <summary>POST /accounts/facebook/complete: the code and state the browser came back with (the client's callback page sends them).</summary>
public sealed class CompleteFacebook : IEndpoint
{
    public sealed record CompleteFacebookRequest(string Code, string State);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapPost("/facebook/complete", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_CompleteFacebook")
            .WithSummary("Finish the Facebook sign-in: connects the Page, or lists the Pages to choose from.");

    private static async Task<Results<Ok<FacebookCompleteDto>, ProblemHttpResult>> HandleAsync(CompleteFacebookRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new CompleteFacebookCommand(request.Code, request.State), ct)).ToOkResult();
}

/// <summary>POST /accounts/facebook/select: the Page chosen when the user manages several.</summary>
public sealed class SelectFacebookPage : IEndpoint
{
    public sealed record SelectFacebookPageRequest(string State, string PageId);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapPost("/facebook/select", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_SelectFacebookPage")
            .WithSummary("Connect the chosen Facebook Page.");

    private static async Task<Results<Ok<FacebookCompleteDto>, ProblemHttpResult>> HandleAsync(SelectFacebookPageRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new SelectFacebookPageCommand(request.State, request.PageId), ct)).ToOkResult();
}

/// <summary>PUT /accounts/{id}/posters: who may post to the account (empty: everyone with social.publish).</summary>
public sealed class SetPosters : IEndpoint
{
    public sealed record SetPostersRequest(IReadOnlyList<string> UserIds);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapPut("/{id:guid}/posters", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_SetPosters")
            .WithSummary("Choose who may post to the account.");

    private static async Task<Results<Ok<AccountDto>, ProblemHttpResult>> HandleAsync(Guid id, SetPostersRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new SetPostersCommand(id, request.UserIds ?? []), ct)).ToOkResult();
}

/// <summary>DELETE /accounts/{id}: disconnect (the stored token is forgotten; the account stays in the history).</summary>
public sealed class Disconnect : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapDelete("/{id:guid}", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_DisconnectAccount")
            .WithSummary("Disconnect an account and forget its token.");

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(Guid id, ISender sender, CancellationToken ct) =>
        (await sender.Send(new DisconnectAccountCommand(id), ct)).ToNoContentResult();
}

/// <summary>POST /accounts/youtube/start: the address to send the browser to (Google's sign-in), and the state it will come back with.</summary>
public sealed class StartYouTube : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapPost("/youtube/start", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_StartYouTube")
            .WithSummary("Start the Google sign-in for a YouTube channel (state and PKCE kept on the server).");

    private static async Task<Results<Ok<YouTubeStartDto>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct, bool ownApp = false) =>
        (await sender.Send(new StartYouTubeCommand(ownApp), ct)).ToOkResult();
}

/// <summary>POST /accounts/youtube/complete: the code and state the browser came back with (the client's callback page sends them); connects the channel.</summary>
public sealed class CompleteYouTube : IEndpoint
{
    public sealed record CompleteYouTubeRequest(string Code, string State);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapPost("/youtube/complete", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_CompleteYouTube")
            .WithSummary("Finish the Google sign-in: connects the channel.");

    private static async Task<Results<Ok<AccountDto>, ProblemHttpResult>> HandleAsync(CompleteYouTubeRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new CompleteYouTubeCommand(request.Code, request.State), ct)).ToOkResult();
}

/// <summary>POST /accounts/x/start: the address to send the browser to, and the state it will come back with.</summary>
public sealed class StartX : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapPost("/x/start", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_StartX")
            .WithSummary("Start the X sign-in (state and PKCE kept on the server).");

    private static async Task<Results<Ok<XStartDto>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct, bool ownApp = false) =>
        (await sender.Send(new StartXCommand(ownApp), ct)).ToOkResult();
}

/// <summary>POST /accounts/x/complete: the code and state the browser came back with (the client's callback page sends them).</summary>
public sealed class CompleteX : IEndpoint
{
    public sealed record CompleteXRequest(string Code, string State);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapPost("/x/complete", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_CompleteX")
            .WithSummary("Finish the X sign-in: connects the account.");

    private static async Task<Results<Ok<AccountDto>, ProblemHttpResult>> HandleAsync(CompleteXRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new CompleteXCommand(request.Code, request.State), ct)).ToOkResult();
}

/// <summary>POST /accounts/instagram/start: the address to send the browser to, the state, and whether Meta has reviewed the app.</summary>
public sealed class StartInstagram : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapPost("/instagram/start", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_StartInstagram")
            .WithSummary("Start the Meta sign-in for Instagram (state and PKCE kept on the server).");

    private static async Task<Results<Ok<InstagramStartDto>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
        (await sender.Send(new StartInstagramCommand(), ct)).ToOkResult();
}

/// <summary>POST /accounts/instagram/complete: the code and state the browser came back with.</summary>
public sealed class CompleteInstagram : IEndpoint
{
    public sealed record CompleteInstagramRequest(string Code, string State);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapPost("/instagram/complete", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_CompleteInstagram")
            .WithSummary("Finish the Instagram sign-in: connects the account, or lists the accounts to choose from.");

    private static async Task<Results<Ok<InstagramCompleteDto>, ProblemHttpResult>> HandleAsync(CompleteInstagramRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new CompleteInstagramCommand(request.Code, request.State), ct)).ToOkResult();
}

/// <summary>POST /accounts/instagram/select: the account chosen when the user has several.</summary>
public sealed class SelectInstagramAccount : IEndpoint
{
    public sealed record SelectInstagramAccountRequest(string State, string AccountId);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapPost("/instagram/select", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_SelectInstagramAccount")
            .WithSummary("Connect the chosen Instagram account.");

    private static async Task<Results<Ok<InstagramCompleteDto>, ProblemHttpResult>> HandleAsync(SelectInstagramAccountRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new SelectInstagramAccountCommand(request.State, request.AccountId), ct)).ToOkResult();
}
