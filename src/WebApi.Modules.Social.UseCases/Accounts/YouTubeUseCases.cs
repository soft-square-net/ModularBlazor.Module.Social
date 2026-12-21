using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Accounts;

public sealed record YouTubeStartDto(string AuthorizeUrl, string State);

/// <summary>Step 1 of the Google sign-in: a state and a PKCE challenge, kept server-side, and the address the browser goes to.</summary>
public sealed record StartYouTubeCommand : ICommand<Result<YouTubeStartDto>>;

public sealed class StartYouTubeHandler(IYouTubeOAuth oauth, SocialSecrets secrets, IRepository<OAuthState> states, AccountConnector connector, Settings.PlatformApps apps,
    IOptions<SocialOptions> options, IAccessScopes access, TimeProvider clock) : ICommandHandler<StartYouTubeCommand, Result<YouTubeStartDto>>
{
    public async ValueTask<Result<YouTubeStartDto>> Handle(StartYouTubeCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<YouTubeStartDto>.Unauthorized("Sign in first.");
        if (!options.Value.YouTube.Configured) return Result<YouTubeStartDto>.Conflict("YouTube is not set up on this platform (the Google client id, secret and redirect address).");
        var ready = await connector.CheckReadyAsync(platformApps: true, ct);
        if (!ready.IsSuccess) return ready.As<YouTubeStartDto>();
        var appsReady = await apps.CheckReadyAsync(ct);
        if (!appsReady.IsSuccess) return appsReady.As<YouTubeStartDto>();

        var id = Guid.NewGuid();
        var state = Pkce.RandomToken();
        var verifier = Pkce.NewVerifier();
        var verifierRef = await secrets.StoreOAuthAsync(id, verifier, ct);
        await states.AddAsync(OAuthState.Start(id, state, SocialNetworkKeys.YouTube, me, verifierRef, clock.GetUtcNow()), ct);
        return new YouTubeStartDto(oauth.BuildAuthorizeUrl(state, Pkce.Challenge(verifier)), state);
    }
}

/// <summary>Step 2, from the client's callback page: the code and state the browser came back with. Connects the channel the sign-in belongs to.</summary>
public sealed record CompleteYouTubeCommand(string Code, string State) : ICommand<Result<AccountDto>>;

public sealed class CompleteYouTubeHandler(IYouTubeOAuth oauth, SocialSecrets secrets, IRepository<OAuthState> states, AccountConnector connector,
    IAccessScopes access, TimeProvider clock) : ICommandHandler<CompleteYouTubeCommand, Result<AccountDto>>
{
    public async ValueTask<Result<AccountDto>> Handle(CompleteYouTubeCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<AccountDto>.Unauthorized("Sign in first.");
        if (string.IsNullOrWhiteSpace(command.Code) || string.IsNullOrWhiteSpace(command.State))
            return Result<AccountDto>.Invalid(new ValidationError("The sign-in did not come back with a code."));

        var state = await states.FirstOrDefaultAsync(new OAuthStateSpec(command.State), ct);
        if (state is null || state.Network != SocialNetworkKeys.YouTube || !state.IsUsable(me, clock.GetUtcNow()))
            return Result<AccountDto>.Forbidden("This sign-in is not yours, has expired or was used already. Start it again.");

        var verifier = await secrets.RevealOAuthAsync(state.Id, state.VerifierRef, ct);
        var exchanged = await oauth.ExchangeCodeAsync(command.Code, verifier, ct);
        if (!exchanged.Ok) return exchanged.Error!.ToResult<AccountDto>();

        // The stored token is the refresh token; the provider asks the channel (no target needed: it is the one the sign-in belongs to).
        var connected = await connector.ConnectAsync(SocialNetworkKeys.YouTube, exchanged.Value!, "", ct);
        if (!connected.IsSuccess) return connected;

        state.Consume(clock.GetUtcNow());
        await states.UpdateAsync(state, ct);
        await secrets.ForgetOAuthAsync(state.Id, state.VerifierRef, ct);
        return connected;
    }
}
