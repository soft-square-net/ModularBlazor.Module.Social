using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Stats;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Legal;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;

namespace soft.square.net.WebApi.Modules.Social.IntegrationTests.UseCases;

/// <summary>
/// What happens to a token when its account is disconnected: revoked at the network where a call exists, never blocking the local disconnect, retried when it fails,
/// and deleted here after the last try. A fake revoker stands in for the networks; nothing leaves the process.
/// </summary>
public class TokenRevocationTests : IDisposable
{
    private readonly Harness _h = new();
    public void Dispose() => _h.Dispose();

    private async Task<SocialAccount> AccountAsync(string network, string external = "acct-1", string? person = null, bool own = false)
    {
        var id = Guid.NewGuid();
        var reference = await _h.Secrets.StoreTokenAsync(id, $"SECRET-{network}-{external}", default);
        var account = SocialAccount.Connect(id, network, external, "Name " + external, reference, "tester", _h.Clock.Now, own, person);
        await _h.Accounts.AddAsync(account, default);
        return account;
    }

    private Task<List<PendingRevocation>> PendingAsync() => _h.Context.PendingRevocations.AsNoTracking().ToListAsync();

    [Theory]
    [InlineData(SocialNetworkKeys.X)]
    [InlineData(SocialNetworkKeys.LinkedIn)]
    [InlineData(SocialNetworkKeys.TikTok)]
    [InlineData(SocialNetworkKeys.YouTube)]
    public async Task Disconnect_revokes_the_token_at_the_network_then_forgets_it(string network)
    {
        var account = await AccountAsync(network);
        var reference = account.SecretRef!;

        Assert.True((await _h.Disconnect().Handle(new DisconnectAccountCommand(account.Id), default)).IsSuccess);

        var call = Assert.Single(_h.Revoker.Calls);
        Assert.Equal((network, $"SECRET-{network}-acct-1", false), call);
        Assert.False(_h.Vault.Holds(reference));
        Assert.Empty(await PendingAsync());
        Assert.Equal(AccountStatus.Disconnected, (await _h.Context.Accounts.AsNoTracking().SingleAsync(a => a.Id == account.Id)).Status);
        Assert.Contains(await _h.Context.Audit.AsNoTracking().ToListAsync(), e => e.Action == AuditActions.TokenRevoked);
    }

    [Theory]
    [InlineData(SocialNetworkKeys.Telegram)]
    [InlineData(SocialNetworkKeys.Facebook)]
    public async Task A_network_without_a_revoke_call_just_forgets_the_token(string network)
    {
        var account = await AccountAsync(network);
        var reference = account.SecretRef!;
        Assert.True((await _h.Disconnect().Handle(new DisconnectAccountCommand(account.Id), default)).IsSuccess);
        Assert.Empty(_h.Revoker.Calls);
        Assert.False(_h.Vault.Holds(reference));
        Assert.Empty(await PendingAsync());
    }

    [Fact]
    public async Task The_tenants_own_app_is_told_to_the_revoker()
    {
        var account = await AccountAsync(SocialNetworkKeys.X, own: true);
        await _h.Disconnect().Handle(new DisconnectAccountCommand(account.Id), default);
        Assert.True(Assert.Single(_h.Revoker.Calls).OwnApp);
    }

    [Theory]
    [InlineData(NetworkErrorKind.Unavailable)]
    [InlineData(NetworkErrorKind.RateLimited)]
    [InlineData(NetworkErrorKind.Rejected)]
    public async Task A_failed_revoke_never_blocks_the_disconnect_and_is_kept_for_a_retry(NetworkErrorKind kind)
    {
        _h.Revoker.Answer = new NetworkError(kind, "down");
        var account = await AccountAsync(SocialNetworkKeys.LinkedIn);
        var reference = account.SecretRef!;

        Assert.True((await _h.Disconnect().Handle(new DisconnectAccountCommand(account.Id), default)).IsSuccess);

        Assert.Equal(AccountStatus.Disconnected, (await _h.Context.Accounts.AsNoTracking().SingleAsync(a => a.Id == account.Id)).Status);
        Assert.True(_h.Vault.Holds(reference)); // kept only until the retry has run
        var item = Assert.Single(await PendingAsync());
        Assert.Equal(reference, item.SecretRef);
        Assert.Equal(1, item.Attempts);
        Assert.Equal(_h.Clock.Now.AddMinutes(15), item.NextAttemptAt);
        Assert.Contains(await _h.Context.Audit.AsNoTracking().ToListAsync(), e => e.Action == AuditActions.TokenRevokeQueued);
    }

    [Fact]
    public async Task A_thrown_error_from_the_revoker_is_treated_like_a_failure_not_a_crash()
    {
        _h.Revoker.Throw = new HttpRequestException("boom SECRET-x-acct-1");
        var account = await AccountAsync(SocialNetworkKeys.X);
        Assert.True((await _h.Disconnect().Handle(new DisconnectAccountCommand(account.Id), default)).IsSuccess);
        var item = Assert.Single(await PendingAsync());
        Assert.Equal("HttpRequestException", item.LastError); // the type only, never the message
    }

    [Fact]
    public async Task A_token_the_network_calls_invalid_counts_as_revoked()
    {
        _h.Revoker.Answer = new NetworkError(NetworkErrorKind.Token, "invalid");
        var account = await AccountAsync(SocialNetworkKeys.YouTube);
        var reference = account.SecretRef!;
        await _h.Disconnect().Handle(new DisconnectAccountCommand(account.Id), default);
        Assert.Empty(await PendingAsync());
        Assert.False(_h.Vault.Holds(reference));
    }

    [Fact]
    public async Task The_retry_waits_for_its_time_then_revokes_and_forgets()
    {
        _h.Revoker.Answer = new NetworkError(NetworkErrorKind.Unavailable, "down");
        var account = await AccountAsync(SocialNetworkKeys.TikTok);
        var reference = account.SecretRef!;
        await _h.Disconnect().Handle(new DisconnectAccountCommand(account.Id), default);
        _h.Revoker.Calls.Clear();

        Assert.Equal(0, await _h.Tokens.RetryDueAsync(10, default)); // not due yet
        Assert.Empty(_h.Revoker.Calls);

        _h.Clock.Advance(TimeSpan.FromMinutes(16));
        _h.Revoker.Answer = null;
        Assert.Equal(1, await _h.Tokens.RetryDueAsync(10, default));

        Assert.Equal("SECRET-tiktok-acct-1", Assert.Single(_h.Revoker.Calls).Token);
        Assert.Empty(await PendingAsync());
        Assert.False(_h.Vault.Holds(reference));
    }

    [Fact]
    public async Task After_the_last_try_the_token_is_deleted_here_even_though_the_network_never_answered()
    {
        _h.Revoker.Answer = new NetworkError(NetworkErrorKind.Unavailable, "down");
        var account = await AccountAsync(SocialNetworkKeys.X);
        var reference = account.SecretRef!;
        await _h.Disconnect().Handle(new DisconnectAccountCommand(account.Id), default);

        for (var i = 1; i < PendingRevocation.MaxAttempts; i++)
        {
            Assert.True(_h.Vault.Holds(reference), $"still kept before try {i + 1}");
            _h.Clock.Advance(TimeSpan.FromDays(2));
            await _h.Tokens.RetryDueAsync(10, default);
        }

        Assert.False(_h.Vault.Holds(reference));
        Assert.Empty(await PendingAsync());
        Assert.Contains(await _h.Context.Audit.AsNoTracking().ToListAsync(), e => e.Action == AuditActions.TokenRevokeAbandoned);
        Assert.Equal(PendingRevocation.MaxAttempts, _h.Revoker.Calls.Count);
    }

    [Fact]
    public async Task No_token_value_reaches_the_audit_trail_or_the_pending_row()
    {
        _h.Revoker.Answer = new NetworkError(NetworkErrorKind.Unavailable, "down SECRET-x-acct-1");
        var account = await AccountAsync(SocialNetworkKeys.X);
        await _h.Disconnect().Handle(new DisconnectAccountCommand(account.Id), default);
        var text = string.Join(" ", (await _h.Context.Audit.AsNoTracking().ToListAsync()).Select(e => e.Detail))
            + string.Join(" ", (await PendingAsync()).Select(p => p.LastError + p.SecretRef));
        Assert.DoesNotContain("SECRET-", text);
    }

    [Fact]
    public async Task A_persons_deletion_request_revokes_the_tokens_and_deletes_comments_and_numbers()
    {
        var account = await AccountAsync(SocialNetworkKeys.TikTok, "open-9");
        var reference = account.SecretRef!;
        var post = SocialPost.Draft("story-1", "rev", "ar", SocialNetworkKeys.TikTok, account.Id, "نص", "https://news.test/s", null, Guid.NewGuid(), 1, _h.Clock.Now);
        await _h.Posts.AddAsync(post, default);
        await _h.Comments.AddAsync(SocialComment.Read(post.Id, SocialNetworkKeys.TikTok, "c-1", null, "قارئ", "تعليق", _h.Clock.Now, _h.Clock.Now), default);
        await _h.Metrics.AddAsync(SocialMetric.Start(post.Id, SocialNetworkKeys.TikTok, _h.Clock.Now), default);

        // TikTok's reason 2 (the TikTok account was deleted): the account is found by its open id, the token is not revoked again (TikTok did it), comments and numbers go.
        var result = await _h.Erasure.EraseAsync([SocialNetworkKeys.TikTok], "open-9", default, byExternalId: true);

        Assert.Equal(1, result.Accounts);
        Assert.Equal(0, await _h.Context.Comments.CountAsync());
        Assert.Equal(0, await _h.Context.Metrics.CountAsync());
        Assert.Empty(_h.Revoker.Calls);
        Assert.False(_h.Vault.Holds(reference));
    }

    [Fact]
    public async Task The_removal_webhook_path_disconnects_without_a_revoke_call_and_leaves_comments()
    {
        var mine = await AccountAsync(SocialNetworkKeys.TikTok, "open-1");
        var other = await AccountAsync(SocialNetworkKeys.TikTok, "open-2");
        var ownApp = await AccountAsync(SocialNetworkKeys.TikTok, "open-1-own", own: true);
        var reference = mine.SecretRef!;

        var count = await _h.Deauthorizer.DisconnectAsync([SocialNetworkKeys.TikTok], "open-1", default, byExternalId: true);

        Assert.Equal(1, count);
        Assert.Empty(_h.Revoker.Calls);
        var after = await _h.Context.Accounts.AsNoTracking().ToListAsync();
        Assert.Equal(AccountStatus.Disconnected, after.Single(a => a.Id == mine.Id).Status);
        Assert.Equal(AccountStatus.Connected, after.Single(a => a.Id == other.Id).Status);
        Assert.Equal(AccountStatus.Connected, after.Single(a => a.Id == ownApp.Id).Status);
        Assert.False(_h.Vault.Holds(reference));
    }

    [Fact]
    public async Task A_deletion_request_through_the_meta_path_revokes_nothing_for_meta()
    {
        var account = await AccountAsync(SocialNetworkKeys.Facebook, "page-1", "100000000000001");
        var reference = account.SecretRef!;
        var result = await _h.Erasure.EraseAsync([SocialNetworkKeys.Facebook, SocialNetworkKeys.Instagram], "100000000000001", default);
        Assert.Equal(1, result.Accounts);
        Assert.Empty(_h.Revoker.Calls);
        Assert.False(_h.Vault.Holds(reference));
    }
}
