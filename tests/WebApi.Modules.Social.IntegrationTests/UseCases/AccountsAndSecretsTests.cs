using Ardalis.Result;
using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Posts;

namespace soft.square.net.WebApi.Modules.Social.IntegrationTests.UseCases;

public class AccountsAndSecretsTests : IDisposable
{
    private readonly Harness _h = new();
    public void Dispose() => _h.Dispose();

    [Fact]
    public async Task The_legal_gate_blocks_connecting_and_the_provider_is_not_even_asked()
    {
        _h.Legal.Complete = false;

        var result = await _h.Connector.ConnectAsync(SocialNetworkKeys.Telegram, "TG-TOKEN", "@newsroom", default);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Contains("legalName", result.Errors.Single());
        Assert.Equal(0, _h.Telegram.Connects);
        Assert.Equal(0, await _h.Context.Accounts.CountAsync());
        Assert.Equal(0, _h.Vault.Count);
    }

    [Fact]
    public async Task A_refused_connection_stores_nothing()
    {
        _h.Telegram.OnConnect = _ => NetworkOutcome<ConnectedTarget>.Fail(NetworkErrorKind.Token, "bot is not an admin");

        var result = await _h.Connector.ConnectAsync(SocialNetworkKeys.Telegram, "TG-TOKEN", "@newsroom", default);

        Assert.False(result.IsSuccess);
        Assert.Equal(0, await _h.Context.Accounts.CountAsync());
        Assert.Equal(0, _h.Vault.Count);
    }

    [Fact]
    public async Task The_token_is_only_in_the_vault_never_in_the_database_the_answer_or_the_audit()
    {
        var result = await _h.Connector.ConnectAsync(SocialNetworkKeys.Telegram, "TG-TOKEN-SECRET-VALUE", "@newsroom", default);

        var json = System.Text.Json.JsonSerializer.Serialize(result.Value);
        Assert.DoesNotContain("TG-TOKEN-SECRET-VALUE", json);
        var stored = await _h.Context.Accounts.SingleAsync();
        Assert.StartsWith("vault:", stored.SecretRef);
        Assert.True(_h.Vault.Holds(stored.SecretRef!));

        // Every string the module wrote, in every table.
        var everything = System.Text.Json.JsonSerializer.Serialize(await _h.Context.Accounts.ToListAsync())
            + System.Text.Json.JsonSerializer.Serialize(await _h.Context.Audit.ToListAsync())
            + System.Text.Json.JsonSerializer.Serialize(await _h.Context.Posts.ToListAsync());
        Assert.DoesNotContain("TG-TOKEN-SECRET-VALUE", everything);
        Assert.NotEmpty(await _h.Context.Audit.ToListAsync());
    }

    [Fact]
    public async Task Connecting_the_same_channel_again_replaces_the_token_and_forgets_the_old_one()
    {
        var first = await _h.ConnectedTelegramAsync("TOKEN-1");
        var oldRef = first.SecretRef!;

        await _h.ConnectedTelegramAsync("TOKEN-2");

        Assert.Equal(1, await _h.Context.Accounts.CountAsync());
        Assert.False(_h.Vault.Holds(oldRef));
        Assert.Equal(1, _h.Vault.Count);
    }

    [Fact]
    public async Task Disconnecting_forgets_the_token()
    {
        var account = await _h.ConnectedTelegramAsync();

        var result = await _h.Disconnect().Handle(new DisconnectAccountCommand(account.Id), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, _h.Vault.Count);
        var stored = await _h.Context.Accounts.SingleAsync();
        Assert.Null(stored.SecretRef);
        Assert.Equal(AccountStatus.Disconnected, stored.Status);
    }

    [Fact]
    public async Task Another_tenant_does_not_see_the_account()
    {
        await _h.ConnectedTelegramAsync();
        using var db = new Data.SocialDatabase();
        await using var other = db.For("globex");
        Assert.Equal(0, await other.Accounts.CountAsync());
    }

    // ---- the Facebook sign-in

    [Fact]
    public async Task Facebook_start_keeps_state_server_side_and_the_pkce_verifier_in_the_vault_only()
    {
        await _h.SetMailboxAsync();
        var start = await _h.StartFacebook().Handle(new StartFacebookCommand(), default);

        Assert.True(start.IsSuccess);
        Assert.Contains("state=" + start.Value.State, start.Value.AuthorizeUrl);
        Assert.Contains("code_challenge=", start.Value.AuthorizeUrl);
        Assert.DoesNotContain("fake-app-secret", start.Value.AuthorizeUrl);
        var state = await _h.Context.OAuthStates.SingleAsync();
        Assert.StartsWith("vault:", state.VerifierRef);
    }

    [Fact]
    public async Task Facebook_start_needs_the_platform_app_and_the_legal_data()
    {
        await _h.SetMailboxAsync();
        _h.Settings.Facebook.AppSecret = "";
        Assert.Equal(ResultStatus.Conflict, (await _h.StartFacebook().Handle(new StartFacebookCommand(), default)).Status);
        _h.Settings.Facebook.AppSecret = "x";
        _h.Legal.Complete = false;
        Assert.Equal(ResultStatus.Conflict, (await _h.StartFacebook().Handle(new StartFacebookCommand(), default)).Status);
    }

    private async Task<string> StartAsync() { await _h.SetMailboxAsync(); return (await _h.StartFacebook().Handle(new StartFacebookCommand(), default)).Value.State; }

    [Fact]
    public async Task One_page_is_connected_at_once_with_the_verifier_given_to_the_exchange()
    {
        var state = await StartAsync();

        var done = await _h.CompleteFacebook().Handle(new CompleteFacebookCommand("the-code", state), default);

        Assert.True(done.IsSuccess);
        Assert.NotNull(done.Value.Connected);
        Assert.NotNull(_h.OAuth.LastVerifier);
        var account = await _h.Context.Accounts.SingleAsync();
        Assert.Equal("page-1", account.ExternalId);
        Assert.Equal("PAGE-TOKEN-1", await _h.Vault.RevealAsync(default!, account.SecretRef!, default));
        Assert.DoesNotContain("PAGE-TOKEN-1", System.Text.Json.JsonSerializer.Serialize(done.Value));
        // The sign-in's own secrets are gone, and the state cannot be used again.
        Assert.Equal(1, _h.Vault.Count);
        var again = await _h.CompleteFacebook().Handle(new CompleteFacebookCommand("the-code", state), default);
        Assert.Equal(ResultStatus.Forbidden, again.Status);
    }

    [Fact]
    public async Task Several_pages_are_listed_then_the_chosen_one_is_connected()
    {
        _h.OAuth.Pages = [new("p1", "One", "T1"), new("p2", "Two", "T2")];
        var state = await StartAsync();

        var listed = await _h.CompleteFacebook().Handle(new CompleteFacebookCommand("code", state), default);
        Assert.Null(listed.Value.Connected);
        Assert.Equal(["p1", "p2"], listed.Value.Pages.Select(p => p.Id));
        Assert.Equal(0, await _h.Context.Accounts.CountAsync());

        var codeAgain = await _h.CompleteFacebook().Handle(new CompleteFacebookCommand("code", state), default);
        Assert.Equal(ResultStatus.Conflict, codeAgain.Status);
        Assert.Equal(1, _h.OAuth.Exchanges);

        var wrong = await _h.SelectFacebookPage().Handle(new SelectFacebookPageCommand(state, "nope"), default);
        Assert.Equal(ResultStatus.Invalid, wrong.Status);

        var chosen = await _h.SelectFacebookPage().Handle(new SelectFacebookPageCommand(state, "p2"), default);
        Assert.Equal("Page p2", chosen.Value.Connected!.DisplayName);
        Assert.Equal(1, await _h.Context.Accounts.CountAsync());
    }

    [Fact]
    public async Task Someone_elses_or_an_expired_or_an_unknown_state_is_forbidden()
    {
        var state = await StartAsync();

        _h.SignInAs("user-2");
        Assert.Equal(ResultStatus.Forbidden, (await _h.CompleteFacebook().Handle(new CompleteFacebookCommand("c", state), default)).Status);
        Assert.Equal(ResultStatus.Forbidden, (await _h.SelectFacebookPage().Handle(new SelectFacebookPageCommand(state, "p"), default)).Status);

        _h.SignInAs("user-1");
        Assert.Equal(ResultStatus.Forbidden, (await _h.CompleteFacebook().Handle(new CompleteFacebookCommand("c", "unknown-state"), default)).Status);

        _h.Clock.Advance(TimeSpan.FromMinutes(16));
        Assert.Equal(ResultStatus.Forbidden, (await _h.CompleteFacebook().Handle(new CompleteFacebookCommand("c", state), default)).Status);
        Assert.Equal(0, _h.OAuth.Exchanges);
    }

    [Fact]
    public async Task A_user_without_pages_gets_a_clear_error_and_nothing_is_stored()
    {
        _h.OAuth.Pages = [];
        var state = await StartAsync();
        var done = await _h.CompleteFacebook().Handle(new CompleteFacebookCommand("c", state), default);
        Assert.Equal(ResultStatus.Invalid, done.Status);
        Assert.Equal(0, await _h.Context.Accounts.CountAsync());
    }
}
