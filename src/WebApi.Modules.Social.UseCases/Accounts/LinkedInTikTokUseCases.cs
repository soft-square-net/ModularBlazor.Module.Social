using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Accounts;

public sealed record LinkedInStartDto(string AuthorizeUrl, string State, bool CommunityManagementApproved);
public sealed record LinkedInOrganizationDto(string Id, string Name);
/// <summary>After the code exchange: the account when the member administers one Page, else the Pages to choose from (no tokens in it).</summary>
public sealed record LinkedInCompleteDto(string State, AccountDto? Account, IReadOnlyList<LinkedInOrganizationDto> Choices);

/// <summary>Step 1 of the LinkedIn sign-in: a state kept server-side and the address the browser goes to.</summary>
public sealed record StartLinkedInCommand(bool OwnApp = false) : ICommand<Result<LinkedInStartDto>>;

public sealed class StartLinkedInHandler(ILinkedInOAuth oauth, SocialSecrets secrets, IRepository<OAuthState> states, AppStart appStart, IOptions<SocialOptions> options,
    IAccessScopes access, TimeProvider clock) : ICommandHandler<StartLinkedInCommand, Result<LinkedInStartDto>>
{
    public async ValueTask<Result<LinkedInStartDto>> Handle(StartLinkedInCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<LinkedInStartDto>.Unauthorized("Sign in first.");
        var ready = await appStart.CheckAsync(SocialNetworkKeys.LinkedIn, command.OwnApp, options.Value.LinkedIn.Configured,
            "LinkedIn is not set up on this platform (the LinkedIn client id, secret and redirect address).", ct);
        if (!ready.IsSuccess) return ready.As<LinkedInStartDto>();

        var id = Guid.NewGuid();
        var state = Pkce.RandomToken();
        var verifierRef = await secrets.StoreOAuthAsync(id, Pkce.NewVerifier(), ct); // unused by LinkedIn; kept so every state has the same shape
        await states.AddAsync(OAuthState.Start(id, state, SocialNetworkKeys.LinkedIn, me, verifierRef, clock.GetUtcNow(), command.OwnApp), ct);
        var url = await oauth.BuildAuthorizeUrlAsync(state, ct);
        return url is null
            ? Result<LinkedInStartDto>.Conflict("The app's client id is not available.")
            : new LinkedInStartDto(url, state, options.Value.LinkedIn.CommunityManagementApproved);
    }
}

public sealed record CompleteLinkedInCommand(string Code, string State) : ICommand<Result<LinkedInCompleteDto>>;

public sealed class CompleteLinkedInHandler(ILinkedInOAuth oauth, SocialSecrets secrets, IRepository<OAuthState> states, LinkedInOrganizations organizations, AppSelection selection,
    IAccessScopes access, TimeProvider clock) : ICommandHandler<CompleteLinkedInCommand, Result<LinkedInCompleteDto>>
{
    public async ValueTask<Result<LinkedInCompleteDto>> Handle(CompleteLinkedInCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<LinkedInCompleteDto>.Unauthorized("Sign in first.");
        if (string.IsNullOrWhiteSpace(command.Code) || string.IsNullOrWhiteSpace(command.State))
            return Result<LinkedInCompleteDto>.Invalid(new ValidationError("The sign-in did not come back with a code."));
        var state = await states.FirstOrDefaultAsync(new OAuthStateSpec(command.State), ct);
        if (state is null || state.Network != SocialNetworkKeys.LinkedIn || !state.IsUsable(me, clock.GetUtcNow()))
            return Result<LinkedInCompleteDto>.Forbidden("This sign-in is not yours, has expired or was used already. Start it again.");
        if (state.UserTokenRef is not null) return Result<LinkedInCompleteDto>.Conflict("The code was used already: choose the Page, or start again.");

        selection.Use(state.OwnApp);
        var exchanged = await oauth.ExchangeCodeAsync(command.Code, ct);
        if (!exchanged.Ok) return exchanged.Error!.ToResult<LinkedInCompleteDto>();
        state.CodeUsed(await secrets.StoreOAuthAsync(state.Id, exchanged.Value!, ct));
        await states.UpdateAsync(state, ct);
        return await organizations.ListOrConnectAsync(state, exchanged.Value!, null, ct);
    }
}

public sealed record SelectLinkedInOrganizationCommand(string State, string OrganizationId) : ICommand<Result<LinkedInCompleteDto>>;

public sealed class SelectLinkedInOrganizationHandler(SocialSecrets secrets, IRepository<OAuthState> states, LinkedInOrganizations organizations, AppSelection selection,
    IAccessScopes access, TimeProvider clock) : ICommandHandler<SelectLinkedInOrganizationCommand, Result<LinkedInCompleteDto>>
{
    public async ValueTask<Result<LinkedInCompleteDto>> Handle(SelectLinkedInOrganizationCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<LinkedInCompleteDto>.Unauthorized("Sign in first.");
        var state = await states.FirstOrDefaultAsync(new OAuthStateSpec(command.State ?? ""), ct);
        if (state is null || state.Network != SocialNetworkKeys.LinkedIn || !state.IsUsable(me, clock.GetUtcNow()) || state.UserTokenRef is null)
            return Result<LinkedInCompleteDto>.Forbidden("This sign-in is not yours, has expired or has no code yet. Start it again.");
        selection.Use(state.OwnApp);
        var token = await secrets.RevealOAuthAsync(state.Id, state.UserTokenRef, ct);
        return await organizations.ListOrConnectAsync(state, token, command.OrganizationId, ct);
    }
}

/// <summary>Lists the organization Pages the member administers and connects the one chosen (or the only one), then ends the sign-in.</summary>
public sealed class LinkedInOrganizations(ILinkedInClient client, AccountConnector connector, SocialSecrets secrets, IRepository<OAuthState> states, TimeProvider clock)
{
    public async Task<Result<LinkedInCompleteDto>> ListOrConnectAsync(OAuthState state, string refreshToken, string? organizationId, CancellationToken ct)
    {
        var listed = await client.ListOrganizationsAsync(refreshToken, ct);
        if (!listed.Ok) return listed.Error!.ToResult<LinkedInCompleteDto>();
        var all = listed.Value!;
        if (all.Count == 0)
            return Result<LinkedInCompleteDto>.Invalid(new ValidationError("This LinkedIn member administers no organization Page (or access to them was not allowed)."));
        var chosen = organizationId is not null ? all.FirstOrDefault(o => o.Id == organizationId) : all.Count == 1 ? all[0] : null;
        if (organizationId is not null && chosen is null) return Result<LinkedInCompleteDto>.Invalid(new ValidationError("That Page is not among the ones the member administers."));
        if (chosen is null) return new LinkedInCompleteDto(state.State, null, [.. all.Select(o => new LinkedInOrganizationDto(o.Id, o.Name))]);

        // The stored credential is the member's refresh token; the target is the organization's id.
        var connected = await connector.ConnectAsync(SocialNetworkKeys.LinkedIn, refreshToken, chosen.Id, ct, state.OwnApp);
        if (!connected.IsSuccess) return connected.As<LinkedInCompleteDto>();
        state.Consume(clock.GetUtcNow());
        await states.UpdateAsync(state, ct);
        await secrets.ForgetOAuthAsync(state.Id, state.VerifierRef, ct);
        if (state.UserTokenRef is not null) await secrets.ForgetOAuthAsync(state.Id, state.UserTokenRef, ct);
        return new LinkedInCompleteDto(state.State, connected.Value, []);
    }
}

// ---- TikTok

public sealed record TikTokStartDto(string AuthorizeUrl, string State, bool Audited);

public sealed record StartTikTokCommand(bool OwnApp = false) : ICommand<Result<TikTokStartDto>>;

public sealed class StartTikTokHandler(ITikTokOAuth oauth, SocialSecrets secrets, IRepository<OAuthState> states, AppStart appStart, IOptions<SocialOptions> options,
    IAccessScopes access, TimeProvider clock) : ICommandHandler<StartTikTokCommand, Result<TikTokStartDto>>
{
    public async ValueTask<Result<TikTokStartDto>> Handle(StartTikTokCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<TikTokStartDto>.Unauthorized("Sign in first.");
        var ready = await appStart.CheckAsync(SocialNetworkKeys.TikTok, command.OwnApp, options.Value.TikTok.Configured,
            "TikTok is not set up on this platform (the TikTok client key, secret and redirect address).", ct);
        if (!ready.IsSuccess) return ready.As<TikTokStartDto>();

        var id = Guid.NewGuid();
        var state = Pkce.RandomToken();
        var verifier = Pkce.NewVerifier();
        var verifierRef = await secrets.StoreOAuthAsync(id, verifier, ct);
        await states.AddAsync(OAuthState.Start(id, state, SocialNetworkKeys.TikTok, me, verifierRef, clock.GetUtcNow(), command.OwnApp), ct);
        var url = await oauth.BuildAuthorizeUrlAsync(state, Pkce.Challenge(verifier), ct);
        return url is null ? Result<TikTokStartDto>.Conflict("The app's client key is not available.") : new TikTokStartDto(url, state, options.Value.TikTok.Audited);
    }
}

public sealed record CompleteTikTokCommand(string Code, string State) : ICommand<Result<AccountDto>>;

public sealed class CompleteTikTokHandler(ITikTokOAuth oauth, SocialSecrets secrets, IRepository<OAuthState> states, AccountConnector connector, AppSelection selection,
    IAccessScopes access, TimeProvider clock) : ICommandHandler<CompleteTikTokCommand, Result<AccountDto>>
{
    public async ValueTask<Result<AccountDto>> Handle(CompleteTikTokCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<AccountDto>.Unauthorized("Sign in first.");
        if (string.IsNullOrWhiteSpace(command.Code) || string.IsNullOrWhiteSpace(command.State))
            return Result<AccountDto>.Invalid(new ValidationError("The sign-in did not come back with a code."));
        var state = await states.FirstOrDefaultAsync(new OAuthStateSpec(command.State), ct);
        if (state is null || state.Network != SocialNetworkKeys.TikTok || !state.IsUsable(me, clock.GetUtcNow()))
            return Result<AccountDto>.Forbidden("This sign-in is not yours, has expired or was used already. Start it again.");

        selection.Use(state.OwnApp);
        var verifier = await secrets.RevealOAuthAsync(state.Id, state.VerifierRef, ct);
        var exchanged = await oauth.ExchangeCodeAsync(command.Code, verifier, ct);
        if (!exchanged.Ok) return exchanged.Error!.ToResult<AccountDto>();
        var connected = await connector.ConnectAsync(SocialNetworkKeys.TikTok, exchanged.Value!, "", ct, state.OwnApp);
        if (!connected.IsSuccess) return connected;
        state.Consume(clock.GetUtcNow());
        await states.UpdateAsync(state, ct);
        await secrets.ForgetOAuthAsync(state.Id, state.VerifierRef, ct);
        return connected;
    }
}
