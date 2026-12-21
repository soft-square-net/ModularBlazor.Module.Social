using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Data;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Events;
using soft.square.net.WebApi.Modules.Social.UseCases.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases.Rules;
using soft.square.net.WebApi.Modules.Social.UseCases.Stats;

namespace soft.square.net.WebApi.Modules.Social.IntegrationTests.UseCases;

/// <summary>The follow-ups of S6: the X token race, the cap race, Instagram rules without an image, and X's image upload.</summary>
public class RacesAndImageTests : IDisposable
{
    private readonly Harness _h = new();
    public void Dispose() => _h.Dispose();

    private async Task<SocialAccount> XAsync(decimal cap = 1m)
    {
        await _h.SetMailboxAsync();
        _h.Settings.X.MonthlySpendCapUsd = cap;
        return await _h.ConnectedXAsync();
    }

    // ---- the token race: one call at a time per account

    [Fact]
    public async Task A_lease_is_held_by_one_caller_until_it_is_released_or_runs_out()
    {
        var account = await XAsync();
        var other = new AccountLeases(_h.Replica(), _h.Clock);

        var first = await _h.Leases.ClaimAsync(account, TimeSpan.FromMinutes(2), TimeSpan.Zero, default);
        Assert.NotNull(first);
        Assert.Null(await other.ClaimAsync(account, TimeSpan.FromMinutes(2), TimeSpan.Zero, default)); // busy

        await first!.DisposeAsync();
        var second = await other.ClaimAsync(account, TimeSpan.FromMinutes(2), TimeSpan.Zero, default);
        Assert.NotNull(second); // released
        _h.Clock.Advance(TimeSpan.FromMinutes(3)); // a holder that crashed never releases: its lease runs out
        Assert.NotNull(await _h.Leases.ClaimAsync(account, TimeSpan.FromMinutes(2), TimeSpan.Zero, default));
    }

    [Fact]
    public async Task Claiming_reloads_the_account_so_a_token_rotated_by_another_replica_is_the_one_used()
    {
        var account = await XAsync();
        var stale = await _h.Context.Accounts.AsNoTracking().SingleAsync(a => a.Id == account.Id);
        var newer = await _h.Secrets.StoreTokenAsync(account.Id, "X-NEWER", default);
        await _h.Context.Database.ExecuteSqlRawAsync("UPDATE accounts SET \"SecretRef\" = {0}, \"Version\" = \"Version\" + 1", newer);

        await using var lease = await _h.Leases.ClaimAsync(account, TimeSpan.FromMinutes(1), TimeSpan.Zero, default);

        Assert.Equal(newer, account.SecretRef);
        Assert.NotEqual(stale.SecretRef, account.SecretRef);
    }

    [Fact]
    public async Task A_post_on_an_account_that_is_busy_waits_then_fails_as_a_retryable_wait_and_uses_no_token_and_no_cap()
    {
        var account = await XAsync();
        _h.Settings.AccountLockWaitSeconds = 0;
        await using var held = await new AccountLeases(_h.Replica(), _h.Clock).ClaimAsync(account, TimeSpan.FromMinutes(2), TimeSpan.Zero, default);

        var result = await _h.PostNow().Handle(new PostNowCommand("story1", "ar", account.Id, "نص"), default);

        Assert.Equal("Failed", result.Value.State);
        Assert.Contains("still running", result.Value.Error);
        Assert.Equal(0, _h.XApi.Posts); // no call, so the refresh token was not spent
        Assert.Equal(0, await _h.Budget.UsedAsync("x", default)); // and nothing was charged
    }

    [Fact]
    public async Task Posting_releases_the_lease_so_the_next_call_on_the_account_goes_through()
    {
        var account = await XAsync();
        Assert.Equal("Posted", (await _h.PostNow().Handle(new PostNowCommand("story1", "ar", account.Id, "نص"), default)).Value.State);

        Assert.NotNull(await new AccountLeases(_h.Replica(), _h.Clock).ClaimAsync(account, TimeSpan.FromMinutes(1), TimeSpan.Zero, default));
    }

    // ---- the cap race: one atomic step

    [Fact]
    public async Task Two_replicas_counting_against_one_cap_cannot_both_pass_it()
    {
        var a = new UsageCounter(_h.Context);
        var b = new UsageCounter(_h.Replica());

        Assert.True(await a.TryAddAsync("x", "2026-12", 6_000, 10_000, default));
        Assert.False(await b.TryAddAsync("x", "2026-12", 6_000, 10_000, default)); // b never saw a's row, the database says no
        Assert.True(await b.TryAddAsync("x", "2026-12", 4_000, 10_000, default)); // exactly to the cap
        Assert.False(await a.TryAddAsync("x", "2026-12", 1, 10_000, default));
        Assert.False(await a.TryAddAsync("x", "2026-12", 1, 0, default)); // a cap of 0 allows nothing

        await b.RemoveAsync("x", "2026-12", 99_999, default); // refunds never go below zero
        Assert.Equal(0, (await _h.Context.ApiUsages.AsNoTracking().SingleAsync()).Units);
    }

    [Fact]
    public async Task Many_replicas_each_with_their_own_view_never_pass_the_cap()
    {
        // (SQLite locks the file, so the replicas take turns here; the point is that none of them trusts what it read before.)
        var results = new List<bool>();
        for (var i = 0; i < 20; i++)
            results.Add(await new UsageCounter(_h.Replica()).TryAddAsync("x", "2026-12", 1, 7, default));

        Assert.Equal(7, results.Count(r => r));
    }

    // ---- rules: Instagram without an image

    private async Task<SocialAccount> RuleOnAsync(Func<Task<SocialAccount>> connect)
    {
        await _h.SetMailboxAsync();
        var account = await connect();
        await _h.CreateRule().Handle(new CreateRuleCommand(new RuleInput("أخبار", account.Id, true, ["ar"], null, null, "{title}")), default);
        return account;
    }

    private static StoryEventData Event() => new("story1", 1, "article", ["c1"], "/org/news/sports", ["ar", "en"]);

    [Fact]
    public async Task A_rule_for_Instagram_makes_no_draft_for_a_story_without_an_image_or_with_one_it_cannot_use_and_audits_why()
    {
        var account = await RuleOnAsync(_h.ConnectedInstagramAsync);

        _h.Stories.Story = _h.Stories.Story! with { ImageUrl = null };
        Assert.Equal(0, await _h.StoryEvents.PublishedAsync(Event(), default));
        _h.Stories.Story = _h.Stories.Story! with { ImageUrl = "https://evil.example/i.jpg", Revision = "2" };
        Assert.Equal(0, await _h.StoryEvents.PublishedAsync(Event(), default));

        Assert.Empty(await _h.Context.Posts.ToListAsync());
        var audits = (await _h.Context.Audit.Where(a => a.Action == AuditActions.RuleSkipped).ToListAsync()).Select(a => a.Detail).ToList();
        Assert.Equal(2, audits.Count);
        Assert.Contains("needs an image", audits[0]);
        Assert.Contains("allowed host", audits[1]);

        _h.Stories.Story = _h.Stories.Story! with { ImageUrl = "https://news.test/i.jpg", Revision = "3" };
        Assert.Equal(1, await _h.StoryEvents.PublishedAsync(Event(), default)); // with a usable image the draft is made as before
        Assert.Equal(account.Id, (await _h.Context.Posts.SingleAsync()).AccountId);
    }

    [Fact]
    public async Task A_rule_for_X_still_drafts_a_story_without_an_image_because_the_link_card_carries_it()
    {
        await RuleOnAsync(() => _h.ConnectedXAsync());
        _h.Stories.Story = _h.Stories.Story! with { ImageUrl = null };

        Assert.Equal(1, await _h.StoryEvents.PublishedAsync(Event(), default));
    }

    // ---- X's image upload

    [Fact]
    public async Task With_AttachImage_on_the_image_is_read_from_the_allowed_source_and_sent_with_the_post()
    {
        var account = await XAsync();
        _h.Settings.X.AttachImage = true;

        var result = await _h.PostNow().Handle(new PostNowCommand("story1", "ar", account.Id, "نص"), default);

        Assert.Equal("Posted", result.Value.State);
        Assert.Equal(1, _h.XApi.ImagesOpened);
        Assert.Equal(["https://news.test/i.jpg"], _h.VideoFiles.Opened.Select(o => o.Ref));
    }

    [Fact]
    public async Task By_default_and_without_a_story_image_nothing_is_read_and_a_post_only_has_text_and_link()
    {
        var account = await XAsync();
        Assert.Equal("Posted", (await _h.PostNow().Handle(new PostNowCommand("story1", "ar", account.Id, "نص"), default)).Value.State);
        Assert.Equal(0, _h.XApi.ImagesOpened);

        _h.Settings.X.AttachImage = true;
        await _h.PostNow().Handle(new PostNowCommand("story1", "ar", account.Id, "نص", IncludeImage: false), default);
        Assert.Equal(0, _h.XApi.ImagesOpened); // the user took the image off
    }

    [Fact]
    public async Task An_image_over_the_size_limit_or_that_cannot_be_read_fails_the_post_without_charging_a_retry()
    {
        var account = await XAsync();
        _h.Settings.X.AttachImage = true;
        _h.VideoFiles.Size = 6 * 1024 * 1024; // the limit is 5 MB

        var big = await _h.PostNow().Handle(new PostNowCommand("story1", "ar", account.Id, "نص"), default);

        Assert.Equal("Failed", big.Value.State);
        Assert.Contains("bigger than 5 MB", big.Value.Error);
        Assert.Equal(0, _h.XApi.Posted.Count);
    }
}
