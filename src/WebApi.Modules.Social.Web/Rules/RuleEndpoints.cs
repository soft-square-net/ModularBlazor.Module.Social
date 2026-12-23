using soft.square.net.WebApi.Modules.Social.UseCases.Rules;

namespace soft.square.net.WebApi.Modules.Social.Web.Rules;

/// <summary>GET /rules: the rules, by name.</summary>
public sealed class ListRules : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder rules) =>
        rules.MapGet("/", HandleAsync)
            .RequirePermission(SocialPermissions.RulesManage, SocialPermissions.AccountsManage)
            .WithName("Social_ListRules")
            .WithSummary("The rules that turn published stories into drafts.");

    private static async Task<Results<Ok<IReadOnlyList<RuleDto>>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
        (await sender.Send(new ListRulesQuery(), ct)).ToOkResult();
}

/// <summary>The body of a rule, for create and update.</summary>
public sealed record RuleRequest(string Name, Guid AccountId, bool Enabled, IReadOnlyList<string>? Cultures, IReadOnlyList<string>? Sections,
    IReadOnlyList<string>? Categories, string? TextTemplate,
    bool RequiresApproval = true, bool AuthorMayApprove = false, string? Source = null, int? TournamentId = null)
{
    internal RuleInput ToInput() => new(Name, AccountId, Enabled, Cultures, Sections, Categories, TextTemplate, RequiresApproval, AuthorMayApprove, Source, TournamentId);
}

/// <summary>POST /rules: a new rule. A rule only ever makes drafts; nothing is sent by itself.</summary>
public sealed class CreateRule : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder rules) =>
        rules.MapPost("/", HandleAsync)
            .RequirePermission(SocialPermissions.RulesManage)
            .WithName("Social_CreateRule")
            .WithSummary("Create a rule.");

    private static async Task<Results<Ok<RuleDto>, ProblemHttpResult>> HandleAsync(RuleRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new CreateRuleCommand(request.ToInput()), ct)).ToOkResult();
}

/// <summary>PUT /rules/{id}: change a rule (also switches it on or off).</summary>
public sealed class UpdateRule : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder rules) =>
        rules.MapPut("/{id:guid}", HandleAsync)
            .RequirePermission(SocialPermissions.RulesManage)
            .WithName("Social_UpdateRule")
            .WithSummary("Change a rule.");

    private static async Task<Results<Ok<RuleDto>, ProblemHttpResult>> HandleAsync(Guid id, RuleRequest request, ISender sender, CancellationToken ct) =>
        (await sender.Send(new UpdateRuleCommand(id, request.ToInput()), ct)).ToOkResult();
}

/// <summary>DELETE /rules/{id}: delete a rule; its drafts and posts stay.</summary>
public sealed class DeleteRule : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder rules) =>
        rules.MapDelete("/{id:guid}", HandleAsync)
            .RequirePermission(SocialPermissions.RulesManage)
            .WithName("Social_DeleteRule")
            .WithSummary("Delete a rule.");

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(Guid id, ISender sender, CancellationToken ct) =>
        (await sender.Send(new DeleteRuleCommand(id), ct)).ToNoContentResult();
}
