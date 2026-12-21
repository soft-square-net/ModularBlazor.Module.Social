using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Accounts;

public sealed record XStartDto(string AuthorizeUrl, string State);

/// <summary>Step 1 of the X sign-in: a state and a PKCE challenge, kept server-side, and the address the browser goes to.</summary>
public sealed record StartXCommand : ICommand<Result<XStartDto>>;

public sealed class StartXHandler(IXOAuth oauth, SocialSecrets secrets, IRepository<OAuthState> states, AccountConnector connector, Settings.PlatformApps apps,
    IOptions<SocialOptions> options, IAccessScopes access, TimeProvider clock) : ICommandHandler<StartXCommand, Result<XStartDto>>
{
    public async ValueTask<Result<XStartDto>> Handle(StartXCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<XStartDto>.Unauthorized("Sign in first.");
        if (!options.Value.X.Configured) return Result<XStartDto>.Conflict("X is not set up on this platform (the X client id, secret and redirect address).");
        var ready = await connector.CheckReadyAsync(platformApps: true, ct);
        if (!ready.IsSuccess) return ready.As<XStartDto>();
        var appsReady = await apps.CheckReadyAsync(ct);
        if (!appsReady.IsSuccess) return appsReady.As<XStartDto>();

        var id = Guid.NewGuid();
        var state = Pkce.RandomToken();
        var verifier = Pkce.NewVerifier();
        var verifierRef = await secrets.StoreOAuthAsync(id, verifier, ct);
        await states.AddAsync(OAuthState.Start(id, state, SocialNetworkKeys.X, me, verifierRef, clock.GetUtcNow()), ct);
        return new XStartDto(oauth.BuildAuthorizeUrl(state, Pkce.Challenge(verifier)), state);
    }
}

/// <summary>Step 2, from the client's callback page: the code and state the browser came back with. Connects the X account the sign-in belongs to.</summary>
public sealed record CompleteXCommand(string Code, string State) : ICommand<Result<AccountDto>>;

public sealed class CompleteXHandler(IXOAuth oauth, SocialSecrets secrets, IRepository<OAuthState> states, AccountConnector connector,
    IAccessScopes access, TimeProvider clock) : ICommandHandler<CompleteXCommand, Result<AccountDto>>
{
    public async ValueTask<Result<AccountDto>> Handle(CompleteXCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<AccountDto>.Unauthorized("Sign in first.");
        if (string.IsNullOrWhiteSpace(command.Code) || string.IsNullOrWhiteSpace(command.State))
            return Result<AccountDto>.Invalid(new ValidationError("The sign-in did not come back with a code."));

        var state = await states.FirstOrDefaultAsync(new OAuthStateSpec(command.State), ct);
        if (state is null || state.Network != SocialNetworkKeys.X || !state.IsUsable(me, clock.GetUtcNow()))
            return Result<AccountDto>.Forbidden("This sign-in is not yours, has expired or was used already. Start it again.");

        var verifier = await secrets.RevealOAuthAsync(state.Id, state.VerifierRef, ct);
        var exchanged = await oauth.ExchangeCodeAsync(command.Code, verifier, ct);
        if (!exchanged.Ok) return exchanged.Error!.ToResult<AccountDto>();

        // The stored token is the refresh token (X rotates it: the connector keeps the newest); the provider asks X who it is.
        var connected = await connector.ConnectAsync(SocialNetworkKeys.X, exchanged.Value!, "", ct);
        if (!connected.IsSuccess) return connected;

        state.Consume(clock.GetUtcNow());
        await states.UpdateAsync(state, ct);
        await secrets.ForgetOAuthAsync(state.Id, state.VerifierRef, ct);
        return connected;
    }
}
