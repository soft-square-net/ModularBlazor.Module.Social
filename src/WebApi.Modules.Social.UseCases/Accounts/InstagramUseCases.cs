using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Accounts;

public sealed record InstagramStartDto(string AuthorizeUrl, string State, bool AppReviewed);
public sealed record InstagramAccountDto(string Id, string Username, string PageName);
/// <summary>After the code exchange: the account when there was one, else the accounts to choose from (no tokens in it).</summary>
public sealed record InstagramCompleteDto(string State, AccountDto? Account, IReadOnlyList<InstagramAccountDto> Choices);

/// <summary>Step 1 of the Meta business login for Instagram: a state and a PKCE challenge, kept server-side, and the address the browser goes to.</summary>
public sealed record StartInstagramCommand : ICommand<Result<InstagramStartDto>>;

public sealed class StartInstagramHandler(IInstagramOAuth oauth, SocialSecrets secrets, IRepository<OAuthState> states, AccountConnector connector, Settings.PlatformApps apps,
    IOptions<SocialOptions> options, IAccessScopes access, TimeProvider clock) : ICommandHandler<StartInstagramCommand, Result<InstagramStartDto>>
{
    public async ValueTask<Result<InstagramStartDto>> Handle(StartInstagramCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<InstagramStartDto>.Unauthorized("Sign in first.");
        var o = options.Value;
        if (!o.Instagram.Configured(o.Facebook)) return Result<InstagramStartDto>.Conflict("Instagram is not set up on this platform (the Meta app and the Instagram redirect address).");
        var ready = await connector.CheckReadyAsync(platformApps: true, ct);
        if (!ready.IsSuccess) return ready.As<InstagramStartDto>();
        var appsReady = await apps.CheckReadyAsync(ct);
        if (!appsReady.IsSuccess) return appsReady.As<InstagramStartDto>();

        var id = Guid.NewGuid();
        var state = Pkce.RandomToken();
        var verifier = Pkce.NewVerifier();
        var verifierRef = await secrets.StoreOAuthAsync(id, verifier, ct);
        await states.AddAsync(OAuthState.Start(id, state, SocialNetworkKeys.Instagram, me, verifierRef, clock.GetUtcNow()), ct);
        return new InstagramStartDto(oauth.BuildAuthorizeUrl(state, Pkce.Challenge(verifier)), state, o.Instagram.AppReviewed);
    }
}

public sealed record CompleteInstagramCommand(string Code, string State) : ICommand<Result<InstagramCompleteDto>>;

public sealed class CompleteInstagramHandler(IInstagramOAuth oauth, SocialSecrets secrets, IRepository<OAuthState> states, InstagramAccounts accounts,
    IAccessScopes access, TimeProvider clock) : ICommandHandler<CompleteInstagramCommand, Result<InstagramCompleteDto>>
{
    public async ValueTask<Result<InstagramCompleteDto>> Handle(CompleteInstagramCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<InstagramCompleteDto>.Unauthorized("Sign in first.");
        if (string.IsNullOrWhiteSpace(command.Code) || string.IsNullOrWhiteSpace(command.State))
            return Result<InstagramCompleteDto>.Invalid(new ValidationError("The sign-in did not come back with a code."));
        var state = await states.FirstOrDefaultAsync(new OAuthStateSpec(command.State), ct);
        if (state is null || state.Network != SocialNetworkKeys.Instagram || !state.IsUsable(me, clock.GetUtcNow()))
            return Result<InstagramCompleteDto>.Forbidden("This sign-in is not yours, has expired or was used already. Start it again.");
        if (state.UserTokenRef is not null) return Result<InstagramCompleteDto>.Conflict("The code was used already: choose the account, or start again.");

        var verifier = await secrets.RevealOAuthAsync(state.Id, state.VerifierRef, ct);
        var exchanged = await oauth.ExchangeCodeAsync(command.Code, verifier, ct);
        if (!exchanged.Ok) return exchanged.Error!.ToResult<InstagramCompleteDto>();
        state.CodeUsed(await secrets.StoreOAuthAsync(state.Id, exchanged.Value!, ct));
        await states.UpdateAsync(state, ct);
        return await accounts.ListOrConnectAsync(state, exchanged.Value!, null, ct);
    }
}

/// <summary>Step 3 (more than one account): the one the admin chose.</summary>
public sealed record SelectInstagramAccountCommand(string State, string AccountId) : ICommand<Result<InstagramCompleteDto>>;

public sealed class SelectInstagramAccountHandler(SocialSecrets secrets, IRepository<OAuthState> states, InstagramAccounts accounts, IAccessScopes access,
    TimeProvider clock) : ICommandHandler<SelectInstagramAccountCommand, Result<InstagramCompleteDto>>
{
    public async ValueTask<Result<InstagramCompleteDto>> Handle(SelectInstagramAccountCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<InstagramCompleteDto>.Unauthorized("Sign in first.");
        var state = await states.FirstOrDefaultAsync(new OAuthStateSpec(command.State ?? ""), ct);
        if (state is null || state.Network != SocialNetworkKeys.Instagram || !state.IsUsable(me, clock.GetUtcNow()) || state.UserTokenRef is null)
            return Result<InstagramCompleteDto>.Forbidden("This sign-in is not yours, has expired or has no code yet. Start it again.");
        var userToken = await secrets.RevealOAuthAsync(state.Id, state.UserTokenRef, ct);
        return await accounts.ListOrConnectAsync(state, userToken, command.AccountId, ct);
    }
}

/// <summary>Lists the Instagram professional accounts the user's Pages are linked to and connects the one chosen (or the only one), then ends the sign-in.</summary>
public sealed class InstagramAccounts(IInstagramOAuth oauth, AccountConnector connector, SocialSecrets secrets, IRepository<OAuthState> states, TimeProvider clock)
{
    public async Task<Result<InstagramCompleteDto>> ListOrConnectAsync(OAuthState state, string userToken, string? accountId, CancellationToken ct)
    {
        var listed = await oauth.ListAccountsAsync(userToken, ct);
        if (!listed.Ok) return listed.Error!.ToResult<InstagramCompleteDto>();
        var all = listed.Value!;
        if (all.Count == 0)
            return Result<InstagramCompleteDto>.Invalid(new ValidationError("No Instagram professional account is linked to a Page this user manages (or access to them was not allowed)."));

        var chosen = accountId is not null ? all.FirstOrDefault(a => a.Id == accountId) : all.Count == 1 ? all[0] : null;
        if (accountId is not null && chosen is null) return Result<InstagramCompleteDto>.Invalid(new ValidationError("That account is not among the user's Instagram accounts."));
        if (chosen is null) return new InstagramCompleteDto(state.State, null, [.. all.Select(a => new InstagramAccountDto(a.Id, a.Username, a.PageName))]);

        // The stored credential is the linked Page's token; the target is the Instagram account's id.
        var person = await oauth.GetUserIdAsync(userToken, ct); // see FacebookPages: the person Meta's deletion callback names
        var connected = await connector.ConnectAsync(SocialNetworkKeys.Instagram, chosen.PageAccessToken, chosen.Id, ct, platformUserId: person.Ok ? person.Value : null);
        if (!connected.IsSuccess) return connected.As<InstagramCompleteDto>();

        state.Consume(clock.GetUtcNow());
        await states.UpdateAsync(state, ct);
        await secrets.ForgetOAuthAsync(state.Id, state.VerifierRef, ct);
        if (state.UserTokenRef is not null) await secrets.ForgetOAuthAsync(state.Id, state.UserTokenRef, ct);
        return new InstagramCompleteDto(state.State, connected.Value, []);
    }
}
