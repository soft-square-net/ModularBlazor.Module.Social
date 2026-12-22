using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Accounts;

public sealed record ListAccountsQuery(bool IncludeDisconnected = true) : IQuery<Result<IReadOnlyList<AccountDto>>>;

public sealed class ListAccountsHandler(IReadRepository<SocialAccount> accounts) : IQueryHandler<ListAccountsQuery, Result<IReadOnlyList<AccountDto>>>
{
    public async ValueTask<Result<IReadOnlyList<AccountDto>>> Handle(ListAccountsQuery query, CancellationToken ct) =>
        Result.Success<IReadOnlyList<AccountDto>>([.. (await accounts.ListAsync(new AccountsListSpec(query.IncludeDisconnected), ct)).Select(AccountDto.From)]);
}

/// <summary>What the Accounts page needs to gate its Connect buttons.</summary>
public sealed record GetReadinessQuery : IQuery<Result<ReadinessDto>>;

public sealed class GetReadinessHandler(ILegalEntityStatusReader legal, IOptions<SocialOptions> options, SocialNetworks networks, Settings.PlatformApps apps, Stats.UsageBudget budget, Legal.LegalSnapshots? legalCopy = null)
    : IQueryHandler<GetReadinessQuery, Result<ReadinessDto>>
{
    public async ValueTask<Result<ReadinessDto>> Handle(GetReadinessQuery query, CancellationToken ct)
    {
        var status = await legal.GetStatusAsync(ct);
        if (legalCopy is not null) await legalCopy.RefreshAsync(status, ct);
        var o = options.Value;
        return new ReadinessDto(LegalEntityDto.From(status), status.IsComplete,
            networks.Get(SocialNetworkKeys.Telegram) is not null, networks.Get(SocialNetworkKeys.Facebook) is not null && o.Facebook.Configured,
            string.IsNullOrWhiteSpace(o.SiteBaseUrl) ? null : o.SiteBaseUrl, await apps.MailboxSetAsync(ct), status.PlatformAppsComplete,
            networks.Get(SocialNetworkKeys.YouTube) is not null && o.YouTube.Configured, o.YouTube.ApiProjectAudited,
            networks.Get(SocialNetworkKeys.X) is not null && o.X.Configured, o.X.CostPerPostUsd, o.X.MonthlySpendCapUsd, await budget.UsedAsync(SocialNetworkKeys.X, ct) / 1_000_000m,
            networks.Get(SocialNetworkKeys.Instagram) is not null && o.Instagram.Configured(o.Facebook), o.Instagram.AppReviewed,
            networks.Get(SocialNetworkKeys.LinkedIn) is not null && o.LinkedIn.Configured, o.LinkedIn.CommunityManagementApproved,
            networks.Get(SocialNetworkKeys.TikTok) is not null && o.TikTok.Configured, o.TikTok.Audited, o.OwnApps.Enabled);
    }
}

/// <summary>Connect a Telegram channel: the bot token (write-only) and the channel (<c>@name</c> or <c>-100…</c>).</summary>
public sealed record ConnectTelegramCommand(string BotToken, string ChannelId) : ICommand<Result<AccountDto>>;

public sealed class ConnectTelegramHandler(AccountConnector connector) : ICommandHandler<ConnectTelegramCommand, Result<AccountDto>>
{
    public ValueTask<Result<AccountDto>> Handle(ConnectTelegramCommand command, CancellationToken ct)
    {
        var token = command.BotToken?.Trim() ?? "";
        var channel = command.ChannelId?.Trim() ?? "";
        if (!TelegramInput.IsBotToken(token)) return Fail("That is not a bot token (it looks like 123456:ABC…, from BotFather).");
        if (!TelegramInput.IsChannel(channel)) return Fail("The channel is its @username or its numeric id (-100…).");
        return new ValueTask<Result<AccountDto>>(connector.ConnectAsync(SocialNetworkKeys.Telegram, token, channel, ct));

        static ValueTask<Result<AccountDto>> Fail(string message) => new(Result<AccountDto>.Invalid(new ValidationError(message)));
    }
}

public static class TelegramInput
{
    /// <summary>A bot token: the bot's numeric id, a colon, and the secret part.</summary>
    public static bool IsBotToken(string value)
    {
        var colon = value.IndexOf(':');
        return colon > 0 && colon < value.Length - 1 && value.Length <= 200 && value[..colon].All(char.IsAsciiDigit)
            && value[(colon + 1)..].All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
    }

    /// <summary><c>@name</c> (5 to 32 letters, digits, underscores) or a numeric chat id.</summary>
    public static bool IsChannel(string value) =>
        value.Length > 1 && value.Length <= 64 &&
        (value[0] == '@' ? value[1..].All(c => char.IsAsciiLetterOrDigit(c) || c == '_') && value.Length >= 6
                         : (value[0] == '-' ? value[1..] : value).All(char.IsAsciiDigit));
}

public sealed record DisconnectAccountCommand(Guid Id) : ICommand<Result>;

public sealed class DisconnectAccountHandler(IRepository<SocialAccount> accounts, TokenDisposal tokens, AuditTrail audit, TimeProvider clock)
    : ICommandHandler<DisconnectAccountCommand, Result>
{
    public async ValueTask<Result> Handle(DisconnectAccountCommand command, CancellationToken ct)
    {
        var account = await accounts.FirstOrDefaultAsync(new AccountByIdSpec(command.Id), ct);
        if (account is null) return Result.NotFound("No such account.");
        if (account.Status == AccountStatus.Disconnected) return Result.Success();
        var reference = account.Disconnect(clock.GetUtcNow());
        await accounts.UpdateAsync(account, ct);
        // The account is disconnected and saved first: the network being slow or down never blocks it. The token is revoked there, or queued to be.
        await tokens.DisposeAsync(account, reference, revokeAtNetwork: true, ct);
        await audit.RecordAsync(AuditActions.AccountDisconnected, account.Id, null, $"{account.Network}: {account.DisplayName}", ct);
        return Result.Success();
    }
}

public sealed record SetPostersCommand(Guid Id, IReadOnlyList<string> UserIds) : ICommand<Result<AccountDto>>;

public sealed class SetPostersHandler(IRepository<SocialAccount> accounts, AuditTrail audit)
    : ICommandHandler<SetPostersCommand, Result<AccountDto>>
{
    public async ValueTask<Result<AccountDto>> Handle(SetPostersCommand command, CancellationToken ct)
    {
        var account = await accounts.FirstOrDefaultAsync(new AccountByIdSpec(command.Id), ct);
        if (account is null) return Result<AccountDto>.NotFound("No such account.");
        account.SetPosters(command.UserIds);
        await accounts.UpdateAsync(account, ct);
        await audit.RecordAsync(AuditActions.AccountPostersChanged, account.Id, null, $"{account.Posters.Count} user(s)", ct);
        return AccountDto.From(account);
    }
}
