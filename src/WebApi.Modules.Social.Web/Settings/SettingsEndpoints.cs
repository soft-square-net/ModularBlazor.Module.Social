using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Settings;

namespace soft.square.net.WebApi.Modules.Social.Web.Settings;

/// <summary>GET /settings: the platform apps' contact mailbox and what Organization says (read-only for social.settings.read).</summary>
public sealed class GetSettings : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder settings) =>
        settings.MapGet("/", HandleAsync)
            .RequirePermission(SocialPermissions.SettingsRead, SocialPermissions.SettingsManage)
            .WithName("Social_GetSettings")
            .WithSummary("The platform apps' settings.");

    private static async Task<Results<Ok<SettingsDto>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
        (await sender.Send(new GetSettingsQuery(), ct)).ToOkResult();
}

/// <summary>PUT /settings: set the contact mailbox (validated, audited).</summary>
public sealed class UpdateSettings : IEndpoint
{
    public sealed record UpdateSettingsRequest(string ContactMailbox);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder settings) =>
        settings.MapPut("/", HandleAsync)
            .RequirePermission(SocialPermissions.SettingsManage)
            .WithName("Social_UpdateSettings")
            .WithSummary("Change the platform apps' contact mailbox.");

    private static async Task<Results<Ok<SettingsDto>, ProblemHttpResult>> HandleAsync(UpdateSettingsRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new UpdateSettingsCommand(request.ContactMailbox), ct)).ToOkResult();
}
