using System.Text.Json;
using Ardalis.Result;
using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Stats;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Events;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases.Stats;

namespace soft.square.net.WebApi.Modules.Social.IntegrationTests.UseCases;

/// <summary>Reading back numbers and comments (S5) over the fakes: no account, no key and no network call.</summary>
public class StatsTests : IDisposable
{
    private readonly Harness _h = new();
    private const string Owner = "replica-1";
    public void Dispose() => _h.Dispose();

    /// <summary>A posted post (Telegram's fake, which here is switched to give numbers).</summary>
    private async Task<(SocialAccount Account, SocialPost Post)> PostedAsync(string story = "story1", bool stats = true, bool comments = true)
    {
        _h.Telegram.SupportsStats = stats; _h.Telegram.SupportsComments = comments;
        var account = (await _h.Accounts.ListAsync()).FirstOrDefault() ?? await _h.ConnectedTelegramAsync();
        var made = await _h.PostNow().Handle(new PostNowCommand(story, "ar", account.Id, "عنوان الخبر " + story), default);
        Assert.True(made.IsSuccess, string.Join(";", made.Errors));
        return (account, await _h.Context.Posts.SingleAsync(p => p.Id == made.Value.Id));
    }

    private async Task<SocialMetric> MetricAsync(Guid postId) => await _h.Context.Metrics.AsNoTracking().SingleAsync(m => m.PostId == postId);

    private static NetworkComment Comment(string id, string text = "تعليق", string? author = "أحمد", int minutesAgo = 5, string? parent = null) =>
        new(id, author, text, new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero).AddMinutes(-minutesAgo), parent);

    // ---- the poller reads what is due

    [Fact]
    public async Task A_posted_post_is_read_stored_and_read_again_by_its_age()
    {
        var (_, post) = await PostedAsync();

        Assert.Equal(1, await _h.Metric.RunDueAsync(Owner, default));

        var metric = await MetricAsync(post.Id);
        Assert.Equal((100, 10, 2, 3), (metric.Views, metric.Likes, metric.Shares, metric.Comments));
        Assert.Equal(_h.Clock.Now, metric.FetchedAt);
        Assert.Equal(_h.Clock.Now.AddMinutes(_h.Settings.Stats.FreshMinutes), metric.NextFetchAt); // a fresh post: often
        Assert.Equal(0, await _h.Metric.RunDueAsync(Owner, default)); // not due again yet
        Assert.Equal(1, _h.Telegram.StatsReads);

        _h.Clock.Advance(TimeSpan.FromDays(3));
        await _h.Metric.RunDueAsync(Owner, default);
        Assert.Equal(_h.Clock.Now.AddMinutes(_h.Settings.Stats.WeekMinutes), (await MetricAsync(post.Id)).NextFetchAt); // older: less often
    }

    [Fact]
    public void The_schedule_is_by_age_and_stops_after_the_maximum()
    {
        var o = new StatsOptions();
        var now = new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);
        Assert.Equal(now.AddMinutes(o.FreshMinutes), MetricSchedule.Next(now.AddHours(-2), now, o));
        Assert.Equal(now.AddMinutes(o.WeekMinutes), MetricSchedule.Next(now.AddDays(-2), now, o));
        Assert.Equal(now.AddMinutes(o.MonthMinutes), MetricSchedule.Next(now.AddDays(-10), now, o));
        Assert.Equal(now.AddMinutes(o.OldMinutes), MetricSchedule.Next(now.AddDays(-40), now, o));
        Assert.Null(MetricSchedule.Next(now.AddDays(-91), now, o));
    }

    [Fact]
    public void The_backoff_doubles_and_has_a_ceiling()
    {
        var o = new StatsOptions { BackoffBaseMinutes = 10, BackoffMaxMinutes = 60 };
        Assert.Equal([10, 20, 40, 60, 60], Enumerable.Range(1, 5).Select(n => (int)MetricSchedule.Backoff(n, o).TotalMinutes));
    }

    [Fact]
    public async Task A_post_older_than_the_limit_is_not_polled_and_a_network_without_numbers_is_marked_and_left_alone()
    {
        var (_, post) = await PostedAsync();
        _h.Clock.Advance(TimeSpan.FromDays(95));
        Assert.Equal(0, await _h.Metric.RunDueAsync(Owner, default)); // outside the window: no row is even made
        Assert.Empty(await _h.Context.Metrics.ToListAsync());

        var h2 = new Harness();
        try
        {
            h2.Telegram.SupportsStats = false; // as the real Telegram Bot API
            var account = await h2.ConnectedTelegramAsync();
            var made = await h2.PostNow().Handle(new PostNowCommand("story1", "ar", account.Id, "x"), default);
            Assert.Equal(0, await h2.Metric.RunDueAsync(Owner, default));
            var metric = await h2.Context.Metrics.SingleAsync();
            Assert.True(metric.Unsupported);
            Assert.Null(metric.NextFetchAt);
            Assert.Equal(0, h2.Telegram.StatsReads);
            h2.Clock.Advance(TimeSpan.FromDays(1));
            Assert.Equal(0, await h2.Metric.RunDueAsync(Owner, default));
            Assert.Equal(0, h2.Telegram.StatsReads);
            Assert.True((await h2.PostStats().Handle(new GetPostStatsQuery(made.Value.Id), default)).Value.Unsupported);
        }
        finally { h2.Dispose(); }
    }

    [Fact]
    public async Task A_post_that_is_deleted_is_no_longer_read_and_keeps_its_numbers()
    {
        var (_, post) = await PostedAsync();
        await _h.Metric.RunDueAsync(Owner, default);
        var deleted = await _h.DeletePost().Handle(new DeletePostCommand(post.Id), default);
        Assert.True(deleted.IsSuccess);

        _h.Clock.Advance(TimeSpan.FromHours(1));
        await _h.Metric.RunDueAsync(Owner, default);

        var metric = await MetricAsync(post.Id);
        Assert.Null(metric.NextFetchAt);
        Assert.Equal(100, metric.Views);
        Assert.Equal(1, _h.Telegram.StatsReads);
    }

    // ---- failures, limits, the lease

    [Fact]
    public async Task A_failed_read_backs_off_keeps_the_old_numbers_and_a_rate_limit_waits_as_long_as_asked()
    {
        var (_, post) = await PostedAsync();
        await _h.Metric.RunDueAsync(Owner, default);
        _h.Clock.Advance(TimeSpan.FromMinutes(20));

        _h.Telegram.OnStats = _ => NetworkOutcome<PostStats>.Fail(NetworkErrorKind.Unavailable, "down");
        await _h.Metric.RunDueAsync(Owner, default);
        var first = await MetricAsync(post.Id);
        Assert.Equal(1, first.FailedAttempts);
        Assert.Equal(_h.Clock.Now.AddMinutes(10), first.NextFetchAt);
        Assert.Equal(100, first.Views); // the last numbers are kept

        _h.Clock.Advance(TimeSpan.FromMinutes(10));
        await _h.Metric.RunDueAsync(Owner, default);
        Assert.Equal(_h.Clock.Now.AddMinutes(20), (await MetricAsync(post.Id)).NextFetchAt);

        _h.Clock.Advance(TimeSpan.FromMinutes(20));
        _h.Telegram.OnStats = _ => NetworkOutcome<PostStats>.Fail(NetworkErrorKind.RateLimited, "slow", TimeSpan.FromHours(5));
        await _h.Metric.RunDueAsync(Owner, default);
        Assert.Equal(_h.Clock.Now.AddHours(5), (await MetricAsync(post.Id)).NextFetchAt); // the longer of the backoff and what the network asked

        _h.Clock.Advance(TimeSpan.FromHours(5));
        _h.Telegram.OnStats = _ => NetworkOutcome<PostStats>.Success(new PostStats(500, null, null, null));
        await _h.Metric.RunDueAsync(Owner, default);
        var healed = await MetricAsync(post.Id);
        Assert.Equal(0, healed.FailedAttempts);
        Assert.Null(healed.LastError);
        Assert.Equal(500, healed.Views);
        Assert.Null(healed.Likes); // a count the network does not give is null, not 0
    }

    [Fact]
    public async Task A_refused_token_marks_the_account_for_reconnect_and_the_token_is_in_no_audit_text()
    {
        var (account, post) = await PostedAsync();
        _h.Telegram.OnStats = _ => NetworkOutcome<PostStats>.Fail(NetworkErrorKind.Token, "refused");

        await _h.Metric.RunDueAsync(Owner, default);

        Assert.Equal(AccountStatus.NeedsReconnect, (await _h.Context.Accounts.AsNoTracking().SingleAsync(a => a.Id == account.Id)).Status);
        Assert.Equal(["TG-TOKEN"], _h.Telegram.StatsTokens); // revealed for the one call
        var texts = string.Join("|", (await _h.Context.Audit.AsNoTracking().ToListAsync()).Select(a => a.Detail));
        Assert.DoesNotContain("TG-TOKEN", texts);
        Assert.DoesNotContain("TG-TOKEN", (await MetricAsync(post.Id)).LastError ?? "");
    }

    [Fact]
    public async Task A_post_claimed_by_another_replica_is_not_read_twice_and_a_dead_lease_is_taken_over()
    {
        var (_, post) = await PostedAsync();
        var metric = SocialMetric.Start(post.Id, post.Network, _h.Clock.Now);
        Assert.True(metric.TryClaim("replica-A", _h.Clock.Now, _h.Clock.Now.AddMinutes(5)));
        Assert.False(metric.TryClaim("replica-B", _h.Clock.Now, _h.Clock.Now.AddMinutes(5)));
        Assert.True(metric.TryClaim("replica-B", _h.Clock.Now.AddMinutes(6), _h.Clock.Now.AddMinutes(11))); // A's lease ran out
        Assert.True(metric.TryClaim("replica-B", _h.Clock.Now.AddMinutes(7), _h.Clock.Now.AddMinutes(12))); // the holder may renew
    }

    [Fact]
    public async Task The_daily_budget_of_a_network_is_obeyed_and_resets_the_next_quota_day()
    {
        var (_, first) = await PostedAsync("s1", comments: false);
        await PostedAsync("s2", comments: false);
        await PostedAsync("s3", comments: false);
        // Telegram is not limited; limit the budget through the Facebook key by posting nothing: test the budget class on its own.
        _h.Settings.Stats.FacebookDailyCalls = 2;
        var budget = _h.Budget;
        Assert.True(await budget.TryReserveAsync("facebook", 1, default));
        Assert.True(await budget.TryReserveAsync("facebook", 1, default));
        Assert.False(await budget.TryReserveAsync("facebook", 1, default));
        Assert.Equal(2, await budget.UsedAsync("facebook", default));
        Assert.True(await budget.TryReserveAsync("telegram", 999, default)); // not limited, not counted
        Assert.Equal(0, await budget.UsedAsync("telegram", default));

        _h.Clock.Advance(TimeSpan.FromDays(1));
        Assert.True(await budget.TryReserveAsync("facebook", 1, default));
        Assert.NotNull(first);
    }

    [Fact]
    public async Task A_post_whose_networks_budget_is_used_up_waits_without_counting_a_failure()
    {
        _h.Settings.Stats.FacebookDailyCalls = 0;
        var account = await _h.ConnectedTelegramAsync();
        _h.Facebook.SupportsStats = true;
        var fb = await _h.Connector.ConnectAsync(SocialNetworkKeys.Facebook, "FB-TOKEN", "page-1", default);
        Assert.True(fb.IsSuccess, string.Join(";", fb.Errors));
        var made = await _h.PostNow().Handle(new PostNowCommand("story1", "ar", fb.Value.Id, "x"), default);
        Assert.True(made.IsSuccess, string.Join(";", made.Errors));

        await _h.Metric.RunDueAsync(Owner, default);

        var metric = await MetricAsync(made.Value.Id);
        Assert.Equal(0, _h.Facebook.StatsReads);
        Assert.Equal(0, metric.FailedAttempts);
        Assert.Contains("budget", metric.LastError);
        Assert.Equal(_h.Clock.Now.AddHours(1), metric.NextFetchAt);
        Assert.NotNull(account);
    }

    // ---- comments

    [Fact]
    public async Task Comments_are_stored_with_the_display_name_only_cleaned_of_bidi_overrides_and_never_twice()
    {
        var (_, post) = await PostedAsync();
        _h.Telegram.OnComments = _ => NetworkOutcome<CommentBatch>.Success(new CommentBatch([
            Comment("c1", "مرحبا \u202Ebob\u202C بكم", "سارة"),
            Comment("c2", "reply", null, parent: "c1"),
            Comment("c3", "   ")], null));

        await _h.Metric.RunDueAsync(Owner, default);
        _h.Clock.Advance(TimeSpan.FromMinutes(20));
        await _h.Metric.RunDueAsync(Owner, default); // the same comments again

        var stored = await _h.Context.Comments.AsNoTracking().OrderBy(c => c.ExternalId).ToListAsync();
        Assert.Equal(2, stored.Count); // the empty one is skipped, none twice
        Assert.Equal("مرحبا bob بكم", stored[0].Text); // the override controls are gone, the Arabic is kept
        Assert.Equal("سارة", stored[0].AuthorName);
        Assert.Null(stored[1].AuthorName);
        Assert.Equal("c1", stored[1].ParentExternalId);
        Assert.All(stored, c => Assert.Equal(post.Id, c.PostId));
    }

    [Fact]
    public async Task Comment_reading_pages_newest_first_and_stops_at_a_page_with_nothing_new()
    {
        await PostedAsync();
        _h.Settings.Stats.CommentPageSize = 2;
        _h.Settings.Stats.MaxCommentPagesPerRun = 5;
        var all = Enumerable.Range(1, 5).Select(i => Comment("c" + i, "t" + i, minutesAgo: i)).ToList();
        _h.Telegram.OnComments = r =>
        {
            var skip = r.Cursor is null ? 0 : int.Parse(r.Cursor);
            return NetworkOutcome<CommentBatch>.Success(new CommentBatch(all.Skip(skip).Take(r.Max).ToList(), skip + r.Max < all.Count ? (skip + r.Max).ToString() : null));
        };

        await _h.Metric.RunDueAsync(Owner, default);
        Assert.Equal(5, await _h.Context.Comments.CountAsync());
        Assert.Equal(3, _h.Telegram.CommentReads);

        _h.Clock.Advance(TimeSpan.FromMinutes(20));
        await _h.Metric.RunDueAsync(Owner, default);
        Assert.Equal(4, _h.Telegram.CommentReads); // the first page held nothing new: it did not go on
    }

    [Fact]
    public async Task A_comment_failure_does_not_fail_the_numbers()
    {
        var (_, post) = await PostedAsync();
        _h.Telegram.OnComments = _ => NetworkOutcome<CommentBatch>.Fail(NetworkErrorKind.Unavailable, "down");

        await _h.Metric.RunDueAsync(Owner, default);

        Assert.Equal(100, (await MetricAsync(post.Id)).Views);
        Assert.Equal(0, (await MetricAsync(post.Id)).FailedAttempts);
    }

    [Fact]
    public async Task Old_comments_are_deleted_by_the_retention_setting_and_audited()
    {
        var (_, post) = await PostedAsync();
        _h.Settings.Stats.CommentRetentionDays = 0; // kept until the takedown: both are stored
        _h.Telegram.OnComments = _ => NetworkOutcome<CommentBatch>.Success(new CommentBatch([Comment("old", minutesAgo: 60 * 24 * 40), Comment("new")], null));
        await _h.Metric.RunDueAsync(Owner, default);
        Assert.Equal(2, await _h.Context.Comments.CountAsync());
        _h.Settings.Stats.CommentRetentionDays = 30;

        _h.Clock.Advance(TimeSpan.FromMinutes(20));
        await _h.Metric.RunDueAsync(Owner, default);

        Assert.Equal(["new"], (await _h.Context.Comments.ToListAsync()).Select(c => c.ExternalId));
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == AuditActions.CommentsPruned);
        Assert.NotNull(post);
    }

    [Fact]
    public async Task Unpublishing_the_story_deletes_its_comments_but_keeps_the_numbers_and_the_setting_can_keep_them()
    {
        var (_, post) = await PostedAsync();
        _h.Telegram.OnComments = _ => NetworkOutcome<CommentBatch>.Success(new CommentBatch([Comment("c1")], null));
        await _h.Metric.RunDueAsync(Owner, default);
        Assert.Equal(1, await _h.Context.Comments.CountAsync());

        await _h.StoryEvents.ChangedAsync(StoryEventKinds.Unpublished, new StoryEventData("story1", 2, null, null, null, null), default);

        Assert.Equal(0, await _h.Context.Comments.CountAsync());
        Assert.Equal(100, (await MetricAsync(post.Id)).Views);
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == AuditActions.CommentsPurged);

        // and they are not read again for an unpublished story
        _h.Clock.Advance(TimeSpan.FromMinutes(20));
        await _h.Metric.RunDueAsync(Owner, default);
        Assert.Equal(0, await _h.Context.Comments.CountAsync());
    }

    [Fact]
    public async Task With_the_setting_off_an_unpublished_storys_comments_stay()
    {
        await PostedAsync();
        _h.Settings.Stats.PurgeCommentsOnUnpublish = false;
        _h.Telegram.OnComments = _ => NetworkOutcome<CommentBatch>.Success(new CommentBatch([Comment("c1")], null));
        await _h.Metric.RunDueAsync(Owner, default);

        await _h.StoryEvents.ChangedAsync(StoryEventKinds.Unpublished, new StoryEventData("story1", 2, null, null, null, null), default);

        Assert.Equal(1, await _h.Context.Comments.CountAsync());
    }

    [Fact]
    public async Task Taking_a_post_down_deletes_its_comments_and_a_person_can_delete_them_on_request()
    {
        var (_, post) = await PostedAsync();
        _h.Telegram.OnComments = _ => NetworkOutcome<CommentBatch>.Success(new CommentBatch([Comment("c1"), Comment("c2")], null));
        await _h.Metric.RunDueAsync(Owner, default);

        var purged = await _h.PurgeComments().Handle(new PurgeCommentsCommand(post.Id), default);
        Assert.Equal(2, purged.Value);
        Assert.Equal(0, await _h.Context.Comments.CountAsync());
        Assert.Equal(1, await _h.Context.Metrics.CountAsync()); // the numbers stay

        _h.Clock.Advance(TimeSpan.FromMinutes(20));
        await _h.Metric.RunDueAsync(Owner, default);
        Assert.Equal(2, await _h.Context.Comments.CountAsync()); // read again: it was a purge, not a takedown
        await _h.DeletePost().Handle(new DeletePostCommand(post.Id), default);
        Assert.Equal(0, await _h.Context.Comments.CountAsync());
        Assert.Equal(ResultStatus.NotFound, (await _h.PurgeComments().Handle(new PurgeCommentsCommand(Guid.NewGuid()), default)).Status);
    }

    // ---- what people see

    [Fact]
    public async Task The_comments_list_is_paged_newest_first_and_has_no_way_to_answer()
    {
        var (_, post) = await PostedAsync();
        _h.Telegram.OnComments = _ => NetworkOutcome<CommentBatch>.Success(new CommentBatch(Enumerable.Range(1, 5).Select(i => Comment("c" + i, "t" + i, minutesAgo: i)).ToList(), null));
        await _h.Metric.RunDueAsync(Owner, default);

        var page = (await _h.ListComments().Handle(new ListCommentsQuery(post.Id, 1, 2), default)).Value;

        Assert.Equal(5, page.Total);
        Assert.Equal(["c1", "c2"], page.Items.Select(c => c.ExternalId));
        Assert.Equal(Result.Invalid().Status, (await _h.ListComments().Handle(new ListCommentsQuery(post.Id, 0, 2), default)).Status);
        Assert.Equal(ResultStatus.NotFound, (await _h.ListComments().Handle(new ListCommentsQuery(Guid.NewGuid()), default)).Status);
        // The comment record holds no id, picture or link of the commenter, only the display name.
        Assert.Equal(["Id", "PostId", "Network", "ExternalId", "ParentExternalId", "AuthorName", "Text", "PostedAt"], typeof(CommentDto).GetProperties().Select(p => p.Name));
        Assert.DoesNotContain(typeof(ISocialNetwork).GetMethods(), m => m.Name.Contains("Reply", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_storys_totals_add_what_is_known_and_a_post_not_yet_read_adds_nothing()
    {
        await PostedAsync("story1");
        await PostedAsync("story1b");
        await _h.Metric.RunDueAsync(Owner, default);
        _h.Clock.Advance(TimeSpan.FromMinutes(5));
        var one = (await _h.StoryStats().Handle(new GetStoryStatsQuery("story1"), default)).Value;
        Assert.Equal(1, one.Posts);
        Assert.Equal(100, one.Views);
        Assert.Equal(2, one.Shares);
        Assert.Equal("telegram", one.ByNetwork.Single().Network);
        Assert.NotNull(one.OldestFetch);

        var none = (await _h.StoryStats().Handle(new GetStoryStatsQuery("nothing"), default)).Value;
        Assert.Equal(0, none.Posts);
        Assert.Equal(Result.Invalid().Status, (await _h.StoryStats().Handle(new GetStoryStatsQuery(" "), default)).Status);
    }

    [Fact]
    public async Task A_refresh_puts_the_post_back_on_the_list_and_a_network_without_numbers_refuses_it()
    {
        var (_, post) = await PostedAsync();
        await _h.Metric.RunDueAsync(Owner, default);
        Assert.Equal(0, await _h.Metric.RunDueAsync(Owner, default));

        var refreshed = await _h.RefreshStats().Handle(new RefreshStatsCommand(post.Id), default);

        Assert.True(refreshed.IsSuccess);
        Assert.Equal(1, await _h.Metric.RunDueAsync(Owner, default));
        _h.Telegram.SupportsStats = false;
        Assert.Equal(ResultStatus.Conflict, (await _h.RefreshStats().Handle(new RefreshStatsCommand(post.Id), default)).Status);
    }

    // ---- the optional snapshot event

    [Fact]
    public async Task A_snapshot_event_is_published_only_when_asked_and_holds_totals_and_no_person()
    {
        var (_, post) = await PostedAsync();
        _h.Telegram.OnComments = _ => NetworkOutcome<CommentBatch>.Success(new CommentBatch([Comment("c1", "نص التعليق", "سارة")], null));
        await _h.Metric.RunDueAsync(Owner, default);
        Assert.DoesNotContain(_h.Events.Published, e => e.Type == StatsEvents.Snapshot); // off by default

        _h.Settings.Stats.PublishSnapshots = true;
        _h.Clock.Advance(TimeSpan.FromMinutes(20));
        await _h.Metric.RunDueAsync(Owner, default);

        var snapshot = Assert.Single(_h.Events.Published, e => e.Type == StatsEvents.Snapshot);
        var json = snapshot.Data.GetRawText();
        Assert.DoesNotContain("سارة", json);
        Assert.DoesNotContain("نص التعليق", json);
        Assert.DoesNotContain("TG-TOKEN", json);
        var data = snapshot.Data.Deserialize<MetricSnapshot>(IntegrationEnvelope.JsonOptions)!;
        Assert.Equal((post.Id, "story1", 100L), (data.PostId, data.StoryId, data.Views));
    }
}
