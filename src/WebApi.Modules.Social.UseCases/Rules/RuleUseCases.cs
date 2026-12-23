using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Rules;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Rules;

public sealed record ListRulesQuery : IQuery<Result<IReadOnlyList<RuleDto>>>;

public sealed class ListRulesHandler(IReadRepository<SocialRule> rules, IReadRepository<SocialAccount> accounts) : IQueryHandler<ListRulesQuery, Result<IReadOnlyList<RuleDto>>>
{
    public async ValueTask<Result<IReadOnlyList<RuleDto>>> Handle(ListRulesQuery query, CancellationToken ct)
    {
        var names = (await accounts.ListAsync(new AccountsListSpec(), ct)).ToDictionary(a => a.Id, a => a.DisplayName);
        return Result<IReadOnlyList<RuleDto>>.Success([.. (await rules.ListAsync(new RulesListSpec(), ct)).Select(r => RuleDto.From(r, names.GetValueOrDefault(r.AccountId)))]);
    }
}

/// <summary>The fields of a rule, as a person edits them.</summary>
public sealed record RuleInput(string Name, Guid AccountId, bool Enabled, IReadOnlyList<string>? Cultures, IReadOnlyList<string>? Sections,
    IReadOnlyList<string>? Categories, string? TextTemplate,
    bool RequiresApproval = true, bool AuthorMayApprove = false, string? Source = null, int? TournamentId = null);

public sealed record CreateRuleCommand(RuleInput Rule) : ICommand<Result<RuleDto>>;

public sealed class CreateRuleHandler(IRepository<SocialRule> rules, IRepository<SocialAccount> accounts, AuditTrail audit, IAccessScopes access, TimeProvider clock)
    : ICommandHandler<CreateRuleCommand, Result<RuleDto>>
{
    public async ValueTask<Result<RuleDto>> Handle(CreateRuleCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<RuleDto>.Unauthorized("Sign in first.");
        var r = command.Rule;
        var account = await accounts.FirstOrDefaultAsync(new AccountByIdSpec(r.AccountId), ct);
        if (account is null) return Result<RuleDto>.Invalid(new ValidationError("Choose an account."));
        if (Core.SocialNetworkKeys.IsVideo(account.Network)) return Result<RuleDto>.Invalid(new ValidationError("A rule cannot target a YouTube or TikTok account: a video needs a file, so it is made by hand."));
        SocialRule rule;
        try { rule = SocialRule.Create(r.Name, r.AccountId, r.Enabled, r.Cultures, r.Sections, r.Categories, r.TextTemplate, me, clock.GetUtcNow(), r.RequiresApproval, r.AuthorMayApprove, r.Source, r.TournamentId); }
        catch (DomainException e) { return Result<RuleDto>.Invalid(new ValidationError(e.Message)); }
        await rules.AddAsync(rule, ct);
        await audit.RecordAsync(AuditActions.RuleCreated, account.Id, null, $"rule '{rule.Name}'", ct);
        return RuleDto.From(rule, account.DisplayName);
    }
}

public sealed record UpdateRuleCommand(Guid Id, RuleInput Rule) : ICommand<Result<RuleDto>>;

public sealed class UpdateRuleHandler(IRepository<SocialRule> rules, IRepository<SocialAccount> accounts, AuditTrail audit, TimeProvider clock)
    : ICommandHandler<UpdateRuleCommand, Result<RuleDto>>
{
    public async ValueTask<Result<RuleDto>> Handle(UpdateRuleCommand command, CancellationToken ct)
    {
        var rule = await rules.FirstOrDefaultAsync(new RuleByIdSpec(command.Id), ct);
        if (rule is null) return Result<RuleDto>.NotFound("No such rule.");
        var r = command.Rule;
        var account = await accounts.FirstOrDefaultAsync(new AccountByIdSpec(r.AccountId), ct);
        if (account is null) return Result<RuleDto>.Invalid(new ValidationError("Choose an account."));
        if (Core.SocialNetworkKeys.IsVideo(account.Network)) return Result<RuleDto>.Invalid(new ValidationError("A rule cannot target a YouTube or TikTok account: a video needs a file, so it is made by hand."));
        try { rule.Update(r.Name, r.AccountId, r.Enabled, r.Cultures, r.Sections, r.Categories, r.TextTemplate, clock.GetUtcNow(), r.RequiresApproval, r.AuthorMayApprove, r.Source, r.TournamentId); }
        catch (DomainException e) { return Result<RuleDto>.Invalid(new ValidationError(e.Message)); }
        await rules.UpdateAsync(rule, ct);
        await audit.RecordAsync(AuditActions.RuleChanged, account.Id, null, $"rule '{rule.Name}' ({(rule.Enabled ? "on" : "off")})", ct);
        return RuleDto.From(rule, account.DisplayName);
    }
}

public sealed record DeleteRuleCommand(Guid Id) : ICommand<Result>;

/// <summary>Deletes a rule. Its drafts and posts stay (they keep the rule's id).</summary>
public sealed class DeleteRuleHandler(IRepository<SocialRule> rules, AuditTrail audit) : ICommandHandler<DeleteRuleCommand, Result>
{
    public async ValueTask<Result> Handle(DeleteRuleCommand command, CancellationToken ct)
    {
        var rule = await rules.FirstOrDefaultAsync(new RuleByIdSpec(command.Id), ct);
        if (rule is null) return Result.NotFound("No such rule.");
        await rules.DeleteAsync(rule, ct);
        await audit.RecordAsync(AuditActions.RuleDeleted, rule.AccountId, null, $"rule '{rule.Name}'", ct);
        return Result.Success();
    }
}
