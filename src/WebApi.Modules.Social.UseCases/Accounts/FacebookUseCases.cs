using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Accounts;

/// <summary>Step 1: a state and a PKCE challenge, kept server-side, and the address the browser goes to.</summary>
public sealed record StartFacebookCommand : ICommand<Result<FacebookStartDto>>;

public sealed class StartFacebookHandler(IFacebookOAuth oauth, SocialSecrets secrets, IRepository<OAuthState> states, AccountConnector connector, Settings.PlatformApps apps,
    IOptions<SocialOptions> options, IAccessScopes access, TimeProvider clock) : ICommandHandler<StartFacebookCommand, Result<FacebookStartDto>>
{
    public async ValueTask<Result<FacebookStartDto>> Handle(StartFacebookCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<FacebookStartDto>.Unauthorized("Sign in first.");
        if (!options.Value.Facebook.Configured) return Result<FacebookStartDto>.Conflict("Facebook is not set up on this platform (the app id, secret and redirect address).");
        var ready = await connector.CheckReadyAsync(platformApps: true, ct);
        if (!ready.IsSuccess) return ready.As<FacebookStartDto>();
        var appsReady = await apps.CheckReadyAsync(ct);
        if (!appsReady.IsSuccess) return appsReady.As<FacebookStartDto>();

        var id = Guid.NewGuid();
        var state = Pkce.RandomToken();
        var verifier = Pkce.NewVerifier();
        var verifierRef = await secrets.StoreOAuthAsync(id, verifier, ct);
        await states.AddAsync(OAuthState.Start(id, state, SocialNetworkKeys.Facebook, me, verifierRef, clock.GetUtcNow()), ct);
        return new FacebookStartDto(oauth.BuildAuthorizeUrl(state, Pkce.Challenge(verifier)), state);
    }
}

/// <summary>Step 2, from the client's callback page: the code and state the browser came back with.</summary>
public sealed record CompleteFacebookCommand(string Code, string State) : ICommand<Result<FacebookCompleteDto>>;

public sealed class CompleteFacebookHandler(IFacebookOAuth oauth, SocialSecrets secrets, IRepository<OAuthState> states, FacebookPages pages,
    IAccessScopes access, TimeProvider clock) : ICommandHandler<CompleteFacebookCommand, Result<FacebookCompleteDto>>
{
    public async ValueTask<Result<FacebookCompleteDto>> Handle(CompleteFacebookCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<FacebookCompleteDto>.Unauthorized("Sign in first.");
        if (string.IsNullOrWhiteSpace(command.Code) || string.IsNullOrWhiteSpace(command.State))
            return Result<FacebookCompleteDto>.Invalid(new ValidationError("The sign-in did not come back with a code."));

        var state = await states.FirstOrDefaultAsync(new OAuthStateSpec(command.State), ct);
        if (state is null || !state.IsUsable(me, clock.GetUtcNow()))
            return Result<FacebookCompleteDto>.Forbidden("This sign-in is not yours, has expired or was used already. Start it again.");
        if (state.UserTokenRef is not null) return Result<FacebookCompleteDto>.Conflict("The code was used already: choose the Page, or start again.");

        var verifier = await secrets.RevealOAuthAsync(state.Id, state.VerifierRef, ct);
        var exchanged = await oauth.ExchangeCodeAsync(command.Code, verifier, ct);
        if (!exchanged.Ok) return exchanged.Error!.ToResult<FacebookCompleteDto>();

        state.CodeUsed(await secrets.StoreOAuthAsync(state.Id, exchanged.Value!, ct));
        await states.UpdateAsync(state, ct);
        return await pages.ListOrConnectAsync(state, exchanged.Value!, null, ct);
    }
}

/// <summary>Step 3 (more than one Page): the one the admin chose.</summary>
public sealed record SelectFacebookPageCommand(string State, string PageId) : ICommand<Result<FacebookCompleteDto>>;

public sealed class SelectFacebookPageHandler(SocialSecrets secrets, IRepository<OAuthState> states, FacebookPages pages, IAccessScopes access,
    TimeProvider clock) : ICommandHandler<SelectFacebookPageCommand, Result<FacebookCompleteDto>>
{
    public async ValueTask<Result<FacebookCompleteDto>> Handle(SelectFacebookPageCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<FacebookCompleteDto>.Unauthorized("Sign in first.");
        var state = await states.FirstOrDefaultAsync(new OAuthStateSpec(command.State ?? ""), ct);
        if (state is null || !state.IsUsable(me, clock.GetUtcNow()) || state.UserTokenRef is null)
            return Result<FacebookCompleteDto>.Forbidden("This sign-in is not yours, has expired or has no code yet. Start it again.");
        var userToken = await secrets.RevealOAuthAsync(state.Id, state.UserTokenRef, ct);
        return await pages.ListOrConnectAsync(state, userToken, command.PageId, ct);
    }
}

/// <summary>Lists the user's Pages and connects the one chosen (or the only one), then ends the sign-in.</summary>
public sealed class FacebookPages(IFacebookOAuth oauth, AccountConnector connector, SocialSecrets secrets, IRepository<OAuthState> states, TimeProvider clock)
{
    public async Task<Result<FacebookCompleteDto>> ListOrConnectAsync(OAuthState state, string userToken, string? pageId, CancellationToken ct)
    {
        var listed = await oauth.ListPagesAsync(userToken, ct);
        if (!listed.Ok) return listed.Error!.ToResult<FacebookCompleteDto>();
        var all = listed.Value!;
        if (all.Count == 0)
            return Result<FacebookCompleteDto>.Invalid(new ValidationError("That Facebook user manages no Page, or did not allow access to them."));

        var chosen = pageId is not null ? all.FirstOrDefault(p => p.Id == pageId) : all.Count == 1 ? all[0] : null;
        if (pageId is not null && chosen is null) return Result<FacebookCompleteDto>.Invalid(new ValidationError("That Page is not among the user's Pages."));
        if (chosen is null) return new FacebookCompleteDto(state.State, null, [.. all.Select(p => new FacebookPageDto(p.Id, p.Name))]);

        // Meta's deletion callback names the person, not the Page: keep who signed in (best effort: without it the account just cannot be found by the callback).
        var person = await oauth.GetUserIdAsync(userToken, ct);
        var connected = await connector.ConnectAsync(SocialNetworkKeys.Facebook, chosen.AccessToken, chosen.Id, ct, platformUserId: person.Ok ? person.Value : null);
        if (!connected.IsSuccess) return connected.As<FacebookCompleteDto>();

        state.Consume(clock.GetUtcNow());
        await states.UpdateAsync(state, ct);
        await secrets.ForgetOAuthAsync(state.Id, state.VerifierRef, ct);
        if (state.UserTokenRef is not null) await secrets.ForgetOAuthAsync(state.Id, state.UserTokenRef, ct);
        return new FacebookCompleteDto(state.State, connected.Value, []);
    }
}
