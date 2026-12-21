using Ardalis.Result;
using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases.Stats;

namespace soft.square.net.WebApi.Modules.Social.IntegrationTests.UseCases;

/// <summary>X and Instagram (S6) over the fakes: no account, no key and no network call.</summary>
public class XAndInstagramTests : IDisposable
{
    private readonly Harness _h = new();
    public void Dispose() => _h.Dispose();

    private Task<Result<PostDto>> PostAsync(SocialAccount account, string story = "story1", string text = "عنوان الخبر") =>
        _h.PostNow().Handle(new PostNowCommand(story, "ar", account.Id, text), default).AsTask();

    private async Task<SocialAccount> XReadyAsync(decimal cap = 1m)
    {
        await _h.SetMailboxAsync();
        _h.Settings.X.MonthlySpendCapUsd = cap;
        return await _h.ConnectedXAsync();
    }

    // ---- X: connect, the rotating token, the cap

    [Fact]
    public async Task Connecting_X_keeps_the_newest_refresh_token_because_connecting_used_the_first_one_up()
    {
        var account = await XReadyAsync();

        Assert.Equal("@newsroom", account.DisplayName);
        Assert.Equal("1001", account.ExternalId);
        Assert.Equal("X-REFRESH-2", _h.XApi.Current); // the connect call rotated it once
        Assert.Equal("X-REFRESH-2", await _h.Secrets.RevealTokenAsync(account.Id, account.SecretRef!, default)); // and the vault holds the new one, not the dead one
    }

    [Fact]
    public async Task Every_post_uses_the_current_token_and_saves_the_next_one_so_the_second_post_works_and_the_old_items_are_forgotten()
    {
        var account = await XReadyAsync();

        var first = await PostAsync(account, "story1", "الخبر الأول");
        _h.Stories.Story = _h.Stories.Story! with { PublicId = "story2", Path = "/ar/story2", Revision = "1700000001" };
        var second = await PostAsync(account, "story2", "الخبر الثاني");

        Assert.Equal("Posted", first.Value.State);
        Assert.Equal("Posted", second.Value.State);
        Assert.Equal(["X-REFRESH-2", "X-REFRESH-3"], _h.XApi.TokensSeen.Skip(1)); // each call spent the one the last had issued
        var stored = await _h.Context.Accounts.AsNoTracking().SingleAsync(a => a.Id == account.Id);
        Assert.Equal("X-REFRESH-4", await _h.Secrets.RevealTokenAsync(account.Id, stored.SecretRef!, default));
        Assert.Equal(1, _h.Vault.Count); // one live credential, the dead ones are deleted
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == AuditActions.AccountTokenRotated);
        var audits = string.Join("|", (await _h.Context.Audit.ToListAsync()).Select(a => a.Detail));
        Assert.DoesNotContain("X-REFRESH", audits);
    }

    [Fact]
    public async Task A_failed_call_still_saves_the_new_token_because_the_old_one_is_already_dead()
    {
        var account = await XReadyAsync();
        _h.XApi.PostError = new NetworkError(NetworkErrorKind.Rejected, "duplicate");

        var failed = await PostAsync(account);
        Assert.Equal("Failed", failed.Value.State);

        _h.XApi.PostError = null;
        _h.Stories.Story = _h.Stories.Story! with { PublicId = "story2", Path = "/ar/story2", Revision = "2" };
        var next = await PostAsync(account, "story2");
        Assert.Equal("Posted", next.Value.State); // it would have been refused with the dead token
    }

    [Fact]
    public async Task With_the_cap_at_its_default_of_zero_posting_is_blocked_not_unlimited_and_nothing_is_sent()
    {
        var account = await XReadyAsync(cap: 0);

        var result = await PostAsync(account);

        Assert.Equal("Failed", result.Value.State);
        Assert.Contains("spend cap", result.Value.Error);
        Assert.Equal(0, _h.XApi.Posts);
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == AuditActions.SpendCapBlocked);
    }

    [Fact]
    public async Task The_cap_counts_the_estimated_cost_per_post_blocks_the_one_that_would_pass_it_and_gives_back_a_call_that_did_not_go_through()
    {
        var account = await XReadyAsync(cap: 0.015m); // room for one post at 0.01
        Assert.Equal("Posted", (await PostAsync(account)).Value.State);
        Assert.Equal(10_000, await _h.Budget.UsedAsync("x", default));

        _h.Stories.Story = _h.Stories.Story! with { PublicId = "story2", Path = "/ar/story2", Revision = "2" };
        var blocked = await PostAsync(account, "story2");
        Assert.Equal("Failed", blocked.Value.State);
        Assert.Equal(1, _h.XApi.Posted.Count);

        // a call that never reached X gives its reservation back
        _h.Settings.X.MonthlySpendCapUsd = 1m;
        _h.XApi.PostError = new NetworkError(NetworkErrorKind.Unavailable, "down");
        var before = await _h.Budget.UsedAsync("x", default);
        await PostAsync(account, "story2");
        Assert.Equal(before, await _h.Budget.UsedAsync("x", default));
    }

    [Fact]
    public async Task The_cap_is_per_calendar_month_and_the_teaser_and_readiness_show_the_estimated_cost()
    {
        var account = await XReadyAsync(cap: 0.01m);
        await PostAsync(account);
        _h.Clock.Advance(TimeSpan.FromDays(40)); // next month: a new count
        Assert.Equal(0, await _h.Budget.UsedAsync("x", default));

        var teaser = await new PreviewTeaserHandler(_h.Stories, _h.Networks, Microsoft.Extensions.Options.Options.Create(_h.Settings)).Handle(new PreviewTeaserQuery("story1", "ar"), default);
        Assert.Equal(0.01m, teaser.Value.Limits.Single(l => l.Network == "x").EstimatedCostUsd);
        Assert.Null(teaser.Value.Limits.Single(l => l.Network == "facebook").EstimatedCostUsd);

        var readiness = (await _h.Readiness().Handle(new GetReadinessQuery(), default)).Value;
        Assert.True(readiness.XAvailable);
        Assert.Equal((0.01m, 0.01m), (readiness.XCostPerPostUsd, readiness.XMonthlyCapUsd));
        Assert.Equal(0m, readiness.XSpentUsd);
    }

    [Fact]
    public async Task X_text_is_counted_by_X_so_a_teaser_over_its_weighted_limit_is_refused_before_anything_is_sent()
    {
        var account = await XReadyAsync();

        // Arabic letters weigh 1 (inside U+0000-U+10FF), CJK and emoji weigh 2: 141 of them are 282 plus the link's 23 and a line break.
        var refused = await PostAsync(account, text: new string('汉', 141));
        Assert.False(refused.IsSuccess);
        Assert.Equal(0, _h.XApi.Posts);

        var arabic = await PostAsync(account, text: new string('ع', 250)); // 250 + 1 + 23 = 274: fits
        Assert.Equal("Posted", arabic.Value.State);
    }

    [Fact]
    public async Task X_numbers_are_read_by_the_poller_under_the_same_cap_and_a_zero_cap_defers_the_read()
    {
        var account = await XReadyAsync(cap: 1m);
        var post = (await PostAsync(account)).Value;
        _h.Settings.Stats.ReadComments = false;

        Assert.Equal(1, await _h.Metric.RunDueAsync("r1", default));
        var metric = await _h.Context.Metrics.AsNoTracking().SingleAsync(m => m.PostId == post.Id);
        Assert.Equal((500, 20, 7, 4), (metric.Views, metric.Likes, metric.Shares, metric.Comments));
        Assert.Equal(15_000, await _h.Budget.UsedAsync("x", default)); // a post (10,000) and a read (5,000) micro-dollars

        _h.Settings.X.MonthlySpendCapUsd = 0;
        _h.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await _h.Metric.RunDueAsync("r1", default));
        var deferred = await _h.Context.Metrics.AsNoTracking().SingleAsync(m => m.PostId == post.Id);
        Assert.Contains("spend cap", deferred.LastError);
        Assert.Equal(0, deferred.FailedAttempts);
        Assert.Equal(1, _h.XApi.StatsReads);
        Assert.False(((ISocialNetwork)_h.Networks.Get("x")!).SupportsComments); // replies would be a paid search: not read
    }

    [Fact]
    public async Task X_sign_in_has_its_own_state_and_a_state_of_another_network_is_refused()
    {
        await _h.SetMailboxAsync();
        var started = (await _h.StartX().Handle(new StartXCommand(), default)).Value;
        Assert.Contains("code_challenge=", started.AuthorizeUrl);

        var done = await _h.CompleteX().Handle(new CompleteXCommand("code", started.State), default);
        Assert.True(done.IsSuccess, string.Join(";", done.Errors));
        Assert.Equal("x", done.Value.Network);
        Assert.Equal(ResultStatus.Forbidden, (await _h.CompleteX().Handle(new CompleteXCommand("code", started.State), default)).Status); // used already

        var ig = (await _h.StartInstagram().Handle(new StartInstagramCommand(), default)).Value;
        Assert.Equal(ResultStatus.Forbidden, (await _h.CompleteX().Handle(new CompleteXCommand("code", ig.State), default)).Status);
    }

    // ---- Instagram

    [Fact]
    public async Task Instagram_sign_in_connects_the_only_account_with_the_Pages_token_and_shows_the_review_state_up_front()
    {
        await _h.SetMailboxAsync();
        var started = (await _h.StartInstagram().Handle(new StartInstagramCommand(), default)).Value;
        Assert.False(started.AppReviewed); // the default: not reviewed by Meta, and the UI says so before anyone connects

        var done = (await _h.CompleteInstagram().Handle(new CompleteInstagramCommand("code", started.State), default)).Value;

        Assert.Equal("@newsroom_ig", done.Account!.DisplayName);
        var account = await _h.Context.Accounts.AsNoTracking().SingleAsync();
        Assert.Equal("PAGE-TOKEN-1", await _h.Secrets.RevealTokenAsync(account.Id, account.SecretRef!, default));
        Assert.DoesNotContain("PAGE-TOKEN-1", System.Text.Json.JsonSerializer.Serialize(done)); // never returned
        _h.Settings.Instagram.AppReviewed = true;
        Assert.True((await _h.Readiness().Handle(new GetReadinessQuery(), default)).Value.InstagramAppReviewed);
    }

    [Fact]
    public async Task With_several_Instagram_accounts_the_admin_chooses_one_and_a_stranger_cannot_complete_it()
    {
        await _h.SetMailboxAsync();
        _h.InstagramOAuth.Accounts.Add(new("1785", "second_ig", "556", "صفحة ثانية", "PAGE-TOKEN-2"));
        var started = (await _h.StartInstagram().Handle(new StartInstagramCommand(), default)).Value;

        var listed = (await _h.CompleteInstagram().Handle(new CompleteInstagramCommand("code", started.State), default)).Value;
        Assert.Null(listed.Account);
        Assert.Equal(2, listed.Choices.Count);

        _h.SignInAs("someone-else");
        Assert.Equal(ResultStatus.Forbidden, (await _h.SelectInstagram().Handle(new SelectInstagramAccountCommand(started.State, "1785"), default)).Status);
        _h.SignInAs("user-1");
        var chosen = (await _h.SelectInstagram().Handle(new SelectInstagramAccountCommand(started.State, "1785"), default)).Value;
        Assert.Equal("@newsroom_ig", chosen.Account!.DisplayName); // the fake client names every account the same
        Assert.Equal("1785", (await _h.Context.Accounts.AsNoTracking().SingleAsync()).ExternalId);
    }

    [Fact]
    public async Task An_Instagram_post_sends_the_image_and_a_caption_with_the_link_and_saves_the_permalink()
    {
        await _h.SetMailboxAsync();
        var account = await _h.ConnectedInstagramAsync();

        var posted = (await PostAsync(account)).Value;

        Assert.Equal("Posted", posted.State);
        var (image, caption) = Assert.Single(_h.InstagramApi.Published);
        Assert.Equal("https://news.test/i.jpg", image);
        Assert.StartsWith("عنوان الخبر\n\nhttps://news.test/ar/story1", caption);
        Assert.Contains("utm_source=instagram", caption);
        Assert.Equal("https://www.instagram.com/p/ABC/", posted.ExternalUrl);
        Assert.Equal(["PAGE-TOKEN-1"], _h.InstagramApi.TokensSeen);
    }

    [Fact]
    public async Task An_Instagram_post_without_an_image_or_with_one_on_a_host_not_allowed_is_refused_without_calling_Meta()
    {
        await _h.SetMailboxAsync();
        var account = await _h.ConnectedInstagramAsync();

        var none = await _h.PostNow().Handle(new PostNowCommand("story1", "ar", account.Id, "x", IncludeImage: false), default);
        Assert.Equal("Failed", none.Value.State);
        Assert.Contains("needs an image", none.Value.Error);

        _h.Stories.Story = _h.Stories.Story! with { PublicId = "story2", Path = "/ar/story2", Revision = "2", ImageUrl = "https://evil.example/i.jpg" };
        var wrongHost = await PostAsync(account, "story2");
        Assert.Equal("Failed", wrongHost.Value.State);
        Assert.Contains("public https address", wrongHost.Value.Error);

        _h.Stories.Story = _h.Stories.Story! with { PublicId = "story3", Path = "/ar/story3", Revision = "3", ImageUrl = "http://news.test/i.jpg" };
        Assert.Equal("Failed", (await PostAsync(account, "story3")).Value.State); // http, not https
        Assert.Empty(_h.InstagramApi.Published);
    }

    [Fact]
    public async Task Instagram_cannot_delete_a_post_through_the_API_and_says_so_and_a_refused_token_marks_the_account()
    {
        await _h.SetMailboxAsync();
        var account = await _h.ConnectedInstagramAsync();
        var posted = (await PostAsync(account)).Value;

        var deleted = await _h.DeletePost().Handle(new DeletePostCommand(posted.Id), default);
        Assert.False(deleted.IsSuccess);
        Assert.Contains("Delete it in the Instagram app", string.Join(";", deleted.Errors.Concat(deleted.ValidationErrors.Select(v => v.ErrorMessage))));

        _h.Stories.Story = _h.Stories.Story! with { PublicId = "story2", Path = "/ar/story2", Revision = "2" };
        _h.InstagramApi.PublishError = new NetworkError(NetworkErrorKind.Token, "refused");
        await PostAsync(account, "story2");
        Assert.Equal(AccountStatus.NeedsReconnect, (await _h.Context.Accounts.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Instagram_numbers_are_read_by_the_poller_with_views_left_unknown_and_Instagram_has_its_own_daily_budget()
    {
        await _h.SetMailboxAsync();
        var account = await _h.ConnectedInstagramAsync();
        var post = (await PostAsync(account)).Value;

        await _h.Metric.RunDueAsync("r1", default);

        var metric = await _h.Context.Metrics.AsNoTracking().SingleAsync(m => m.PostId == post.Id);
        Assert.Equal((null, 12, null, 3), (metric.Views, metric.Likes, metric.Shares, metric.Comments));
        Assert.True(await _h.Budget.UsedAsync("instagram", default) >= 1);
        Assert.Equal(0, await _h.Budget.UsedAsync("facebook", default));
    }

    [Fact]
    public async Task Both_gate_Connect_on_the_signers_data()
    {
        _h.Legal.HasSigner = false;
        Assert.Equal(ResultStatus.Conflict, (await _h.StartX().Handle(new StartXCommand(), default)).Status);
        Assert.Equal(ResultStatus.Conflict, (await _h.StartInstagram().Handle(new StartInstagramCommand(), default)).Status);
    }
}
