using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;

namespace soft.square.net.WebApi.Modules.Social.Web.Accounts;

/// <summary>POST /accounts/linkedin/start: the address to send the browser to, the state, and whether LinkedIn approved the app's access tier.</summary>
public sealed class StartLinkedIn : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapPost("/linkedin/start", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_StartLinkedIn")
            .WithSummary("Start the LinkedIn sign-in (state kept on the server). ownApp=true uses the tenant's own app.");

    private static async Task<Results<Ok<LinkedInStartDto>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct, bool ownApp = false) =>
        (await sender.Send(new StartLinkedInCommand(ownApp), ct)).ToOkResult();
}

/// <summary>POST /accounts/linkedin/complete: the code and state the browser came back with.</summary>
public sealed class CompleteLinkedIn : IEndpoint
{
    public sealed record CompleteLinkedInRequest(string Code, string State);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapPost("/linkedin/complete", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_CompleteLinkedIn")
            .WithSummary("Finish the LinkedIn sign-in: connects the Page, or lists the Pages to choose from.");

    private static async Task<Results<Ok<LinkedInCompleteDto>, ProblemHttpResult>> HandleAsync(CompleteLinkedInRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new CompleteLinkedInCommand(request.Code, request.State), ct)).ToOkResult();
}

/// <summary>POST /accounts/linkedin/select: the Page chosen when the member administers several.</summary>
public sealed class SelectLinkedInOrganization : IEndpoint
{
    public sealed record SelectLinkedInOrganizationRequest(string State, string OrganizationId);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapPost("/linkedin/select", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_SelectLinkedInOrganization")
            .WithSummary("Connect the chosen LinkedIn Page.");

    private static async Task<Results<Ok<LinkedInCompleteDto>, ProblemHttpResult>> HandleAsync(SelectLinkedInOrganizationRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new SelectLinkedInOrganizationCommand(request.State, request.OrganizationId), ct)).ToOkResult();
}

/// <summary>POST /accounts/tiktok/start: the address to send the browser to, the state, and whether TikTok audited the app.</summary>
public sealed class StartTikTok : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapPost("/tiktok/start", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_StartTikTok")
            .WithSummary("Start the TikTok sign-in (state and PKCE kept on the server). ownApp=true uses the tenant's own app.");

    private static async Task<Results<Ok<TikTokStartDto>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct, bool ownApp = false) =>
        (await sender.Send(new StartTikTokCommand(ownApp), ct)).ToOkResult();
}

/// <summary>POST /accounts/tiktok/complete: the code and state the browser came back with.</summary>
public sealed class CompleteTikTok : IEndpoint
{
    public sealed record CompleteTikTokRequest(string Code, string State);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder accounts) =>
        accounts.MapPost("/tiktok/complete", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_CompleteTikTok")
            .WithSummary("Finish the TikTok sign-in: connects the account.");

    private static async Task<Results<Ok<AccountDto>, ProblemHttpResult>> HandleAsync(CompleteTikTokRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new CompleteTikTokCommand(request.Code, request.State), ct)).ToOkResult();
}

/// <summary>GET /apps: for each network that takes one, whether the tenant registered its own app (the client id only; the secret is never returned).</summary>
public sealed class ListOwnApps : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder apps) =>
        apps.MapGet("/", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage, SocialPermissions.SettingsRead)
            .WithName("Social_ListOwnApps")
            .WithSummary("The tenant's own apps (bring your own app). A secret is never returned.");

    private static async Task<Results<Ok<IReadOnlyList<OwnAppDto>>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
        (await sender.Send(new ListOwnAppsQuery(), ct)).ToOkResult();
}

/// <summary>PUT /apps/{network}: register or replace the tenant's own app. The secret is write-only.</summary>
public sealed class SetOwnApp : IEndpoint
{
    public sealed record SetOwnAppRequest(string ClientId, string ClientSecret);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder apps) =>
        apps.MapPut("/{network}", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_SetOwnApp")
            .WithSummary("Register the tenant's own app for a network (the secret is stored protected and never shown).");

    private static async Task<Results<Ok<OwnAppDto>, ProblemHttpResult>> HandleAsync(string network, SetOwnAppRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new SetOwnAppCommand(network, request.ClientId, request.ClientSecret), ct)).ToOkResult();
}

/// <summary>DELETE /apps/{network}: remove the tenant's own app (refused while an account is connected through it).</summary>
public sealed class RemoveOwnApp : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder apps) =>
        apps.MapDelete("/{network}", HandleAsync)
            .RequirePermission(SocialPermissions.AccountsManage)
            .WithName("Social_RemoveOwnApp")
            .WithSummary("Remove the tenant's own app and forget its secret.");

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(string network, ISender sender, CancellationToken ct) =>
        (await sender.Send(new RemoveOwnAppCommand(network), ct)).ToNoContentResult();
}
