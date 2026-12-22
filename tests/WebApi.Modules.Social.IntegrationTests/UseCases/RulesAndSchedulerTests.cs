using Ardalis.Result;
using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Rules;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Events;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases.Rules;

namespace soft.square.net.WebApi.Modules.Social.IntegrationTests.UseCases;

public class RulesAndSchedulerTests : IDisposable
{
    private readonly Harness _h = new();
    public void Dispose() => _h.Dispose();

    private static StoryEventData Event(int version = 1, string id = "story1", string[]? languages = null, string unit = "/org/news/sports", string[]? categories = null) =>
        new(id, version, "article", categories ?? ["c1"], unit, languages ?? ["ar", "en"]);

    private async Task<(Core.Accounts.SocialAccount Account, RuleDto Rule)> RuleAsync(string template = "🔴 {title}", string[]? sections = null, string[]? cultures = null, bool enabled = true, bool approval = false)
    {
        await _h.SetMailboxAsync();
        var account = await _h.ConnectedTelegramAsync();
        var rule = await _h.CreateRule().Handle(new CreateRuleCommand(new RuleInput("أخبار", account.Id, enabled, cultures ?? ["ar"], sections ?? ["/org/news"], null, template, approval)), default);
        Assert.True(rule.IsSuccess, string.Join(";", rule.ValidationErrors.Select(e => e.ErrorMessage)));
        return (account, rule.Value);
    }

    private async Task OnlyAsync(Core.Accounts.SocialAccount account, params string[] posters)
    {
        var tracked = await _h.Context.Accounts.SingleAsync(a => a.Id == account.Id);
        tracked.SetPosters(posters);
        await _h.Context.SaveChangesAsync();
    }

    private Task<List<SocialPost>> PostsAsync() => _h.Context.Posts.OrderBy(p => p.CreatedAt).ToListAsync();

    [Fact]
    public async Task A_published_story_makes_a_draft_with_the_template_and_a_tagged_link_and_sends_nothing()
    {
        var (account, rule) = await RuleAsync();

        var made = await _h.StoryEvents.PublishedAsync(Event(), default);

        Assert.Equal(1, made);
        var post = Assert.Single(await PostsAsync());
        Assert.Equal(SocialPostState.Draft, post.State);
        Assert.Equal("🔴 عنوان الخبر", post.Text);
        Assert.Equal("https://news.test/ar/story1?utm_source=telegram&utm_medium=social&utm_campaign=newsroom", post.LinkUrl);
        Assert.Equal(rule.Id, post.RuleId);
        Assert.Equal(account.Id, post.AccountId);
        Assert.Equal(0, _h.Telegram.Publishes);
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == "post.drafted");
    }

    [Theory]
    [InlineData("ar")] // the rule lists the story's own language
    [InlineData("")]   // the rule takes any language
    public async Task An_untranslated_story_makes_a_draft_in_its_own_language(string ruleLanguage)
    {
        await RuleAsync(cultures: ruleLanguage.Length == 0 ? [] : [ruleLanguage]);
        _h.Stories.Story = _h.Stories.Story! with { Languages = [] };

        Assert.Equal(1, await _h.StoryEvents.PublishedAsync(Event(languages: []), default));

        Assert.Equal("ar", Assert.Single(await PostsAsync()).Culture);
        Assert.Equal("ar", _h.Stories.Asked[^1]);
    }

    [Fact]
    public async Task An_untranslated_story_in_a_language_the_rule_does_not_list_makes_no_draft()
    {
        await RuleAsync(cultures: ["en"]);

        Assert.Equal(0, await _h.StoryEvents.PublishedAsync(Event(languages: []), default));
    }

    [Fact]
    public async Task A_repeated_event_and_a_second_rule_for_the_same_account_make_one_draft()
    {
        var (account, _) = await RuleAsync();
        await _h.CreateRule().Handle(new CreateRuleCommand(new RuleInput("second", account.Id, true, ["ar"], null, null, "{title}")), default);

        await _h.StoryEvents.PublishedAsync(Event(), default);
        await _h.StoryEvents.PublishedAsync(Event(), default);

        Assert.Single(await PostsAsync());
    }

    [Fact]
    public async Task A_story_outside_the_rule_makes_no_draft()
    {
        await RuleAsync(sections: ["/org/economy"]);
        Assert.Equal(0, await _h.StoryEvents.PublishedAsync(Event(), default));

        await RuleAsync(cultures: ["fr"]);
        Assert.Equal(0, await _h.StoryEvents.PublishedAsync(Event(), default));

        Assert.Empty(await PostsAsync());
    }

    [Fact]
    public async Task A_disabled_rule_makes_no_draft()
    {
        await RuleAsync(enabled: false);
        Assert.Equal(0, await _h.StoryEvents.PublishedAsync(Event(), default));
    }

    [Fact]
    public async Task A_new_story_version_after_a_republish_is_a_new_draft()
    {
        await RuleAsync();
        await _h.StoryEvents.PublishedAsync(Event(1), default);
        _h.Stories.Story = _h.Stories.Story! with { Revision = "1700009999" };

        await _h.StoryEvents.PublishedAsync(Event(2), default);

        Assert.Equal(2, (await PostsAsync()).Count);
    }

    [Fact]
    public async Task Unpublish_flags_every_post_keeps_a_posted_one_and_never_deletes_on_the_network()
    {
        var (account, _) = await RuleAsync();
        await _h.StoryEvents.PublishedAsync(Event(1), default);
        var draft = Assert.Single(await PostsAsync());
        var sent = await _h.SendPost().Handle(new SendPostCommand(draft.Id), default);
        Assert.True(sent.IsSuccess);
        _h.Stories.Story = _h.Stories.Story! with { Revision = "1700009999" };
        await _h.StoryEvents.PublishedAsync(Event(2), default); // a second version, still a draft

        var changed = await _h.StoryEvents.ChangedAsync(StoryEventKinds.Unpublished, Event(3), default);

        Assert.Equal(2, changed);
        var posts = await PostsAsync();
        Assert.All(posts, p => Assert.NotNull(p.UnpublishedAt));
        Assert.Contains(posts, p => p.State == SocialPostState.Posted);
        Assert.Equal(0, _h.Telegram.Deletes);
        Assert.Equal(1, _h.Telegram.Publishes);
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == "post.story-unpublished");
    }

    [Fact]
    public async Task An_older_event_is_dropped_and_an_unpublished_draft_cannot_be_sent()
    {
        await RuleAsync();
        await _h.StoryEvents.PublishedAsync(Event(5), default);

        Assert.Equal(0, await _h.StoryEvents.ChangedAsync(StoryEventKinds.Unpublished, Event(4), default)); // older than the draft's version
        Assert.Equal(1, await _h.StoryEvents.ChangedAsync(StoryEventKinds.Unpublished, Event(6), default));
        Assert.Equal(0, await _h.StoryEvents.ChangedAsync(StoryEventKinds.Unpublished, Event(6), default)); // repeated

        var draft = Assert.Single(await PostsAsync());
        var send = await _h.SendPost().Handle(new SendPostCommand(draft.Id), default);
        Assert.Equal(ResultStatus.Conflict, send.Status);
        Assert.Equal(0, _h.Telegram.Publishes);
    }

    [Fact]
    public async Task An_update_flags_an_unsent_draft_to_be_checked_but_leaves_a_posted_one_alone()
    {
        await RuleAsync();
        await _h.StoryEvents.PublishedAsync(Event(1), default);

        await _h.StoryEvents.ChangedAsync(StoryEventKinds.Updated, Event(2), default);

        var draft = Assert.Single(await PostsAsync());
        Assert.NotNull(draft.StoryChangedAt);
        Assert.Null(draft.UnpublishedAt);
        Assert.Equal(SocialPostState.Draft, draft.State);
    }

    [Fact]
    public async Task Sending_a_draft_with_edited_text_posts_once()
    {
        await RuleAsync();
        await _h.StoryEvents.PublishedAsync(Event(), default);
        var draft = Assert.Single(await PostsAsync());

        var result = await _h.SendPost().Handle(new SendPostCommand(draft.Id, "نص معدّل"), default);
        var again = await _h.SendPost().Handle(new SendPostCommand(draft.Id, "x"), default);

        Assert.Equal("Posted", result.Value.State);
        Assert.Equal("نص معدّل", result.Value.Text);
        Assert.True(again.Value.AlreadySent);
        Assert.Equal(1, _h.Telegram.Publishes);
    }

    [Fact]
    public async Task Only_a_poster_may_send_and_the_text_limit_is_checked()
    {
        var (account, _) = await RuleAsync();
        await OnlyAsync(account, "user-1");
        await _h.StoryEvents.PublishedAsync(Event(), default);
        var draft = Assert.Single(await PostsAsync());

        _h.Telegram.MaxLength = 10;
        var tooLong = await _h.SendPost().Handle(new SendPostCommand(draft.Id), default);
        Assert.Equal(ResultStatus.Invalid, tooLong.Status);

        _h.SignInAs("stranger");
        var denied = await _h.SendPost().Handle(new SendPostCommand(draft.Id), default);
        Assert.Equal(ResultStatus.Forbidden, denied.Status);
        Assert.Equal(0, _h.Telegram.Publishes);
    }

    [Fact]
    public async Task A_cancelled_draft_is_kept_and_a_scheduled_one_is_not_sent_by_the_scheduler()
    {
        await RuleAsync();
        await _h.StoryEvents.PublishedAsync(Event(), default);
        var draft = Assert.Single(await PostsAsync());
        await _h.SchedulePost().Handle(new SchedulePostCommand(draft.Id, _h.Clock.Now.AddMinutes(5)), default);

        var cancelled = await _h.CancelPost().Handle(new CancelPostCommand(draft.Id), default);
        _h.Clock.Advance(TimeSpan.FromMinutes(10));
        var sent = await _h.Runner.RunDueAsync("replica-a", default);

        Assert.Equal("Cancelled", cancelled.Value.State);
        Assert.Equal(0, sent);
        Assert.Equal(0, _h.Telegram.Publishes);
    }

    [Fact]
    public async Task The_scheduler_sends_a_due_post_once_however_often_or_by_whom_it_runs()
    {
        await RuleAsync();
        await _h.StoryEvents.PublishedAsync(Event(), default);
        var draft = Assert.Single(await PostsAsync());
        var scheduled = await _h.SchedulePost().Handle(new SchedulePostCommand(draft.Id, _h.Clock.Now.AddMinutes(5)), default);
        Assert.Equal("Scheduled", scheduled.Value.State);

        Assert.Equal(0, await _h.Runner.RunDueAsync("replica-a", default)); // not due yet
        _h.Clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(1, await _h.Runner.RunDueAsync("replica-a", default));
        Assert.Equal(0, await _h.Runner.RunDueAsync("replica-b", default));

        Assert.Equal(1, _h.Telegram.Publishes);
        Assert.Equal(SocialPostState.Posted, (await PostsAsync()).Single().State);
    }

    [Fact]
    public async Task A_post_leased_by_another_replica_waits_until_the_lease_runs_out()
    {
        await RuleAsync();
        await _h.StoryEvents.PublishedAsync(Event(), default);
        var draft = Assert.Single(await PostsAsync());
        await _h.SchedulePost().Handle(new SchedulePostCommand(draft.Id, _h.Clock.Now.AddMinutes(1)), default);
        _h.Clock.Advance(TimeSpan.FromMinutes(2));
        var held = await _h.Context.Posts.SingleAsync();
        Assert.True(held.TryClaim("crashed-replica", _h.Clock.Now, _h.Clock.Now.AddMinutes(2)));
        await _h.Context.SaveChangesAsync();

        Assert.Equal(0, await _h.Runner.RunDueAsync("replica-b", default)); // held
        _h.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(1, await _h.Runner.RunDueAsync("replica-b", default)); // the lease ran out: taken over
        Assert.Equal(1, _h.Telegram.Publishes);
    }

    [Fact]
    public async Task A_transient_failure_is_tried_again_later_then_gives_up_and_a_rejection_fails_at_once()
    {
        await RuleAsync();
        await _h.StoryEvents.PublishedAsync(Event(), default);
        var draft = Assert.Single(await PostsAsync());
        await _h.SchedulePost().Handle(new SchedulePostCommand(draft.Id, _h.Clock.Now.AddMinutes(1)), default);
        _h.Telegram.OnPublish = () => NetworkOutcome<PublishedItem>.Fail(NetworkErrorKind.Unavailable, "down");

        for (var i = 0; i < 2; i++)
        {
            _h.Clock.Advance(TimeSpan.FromHours(1));
            await _h.Runner.RunDueAsync("replica-a", default);
            var retried = await _h.Context.Posts.AsNoTracking().SingleAsync();
            Assert.Equal(SocialPostState.Scheduled, retried.State);
            Assert.True(retried.DueAt > _h.Clock.Now);
        }
        _h.Clock.Advance(TimeSpan.FromHours(1));
        await _h.Runner.RunDueAsync("replica-a", default); // the third try (MaxAttempts 3)

        var last = await _h.Context.Posts.AsNoTracking().SingleAsync();
        Assert.Equal(SocialPostState.Failed, last.State);
        Assert.Equal(3, last.Attempts);
        Assert.Equal(3, _h.Telegram.Publishes);
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == "post.retry-scheduled");

        // A rejection is final at the first try.
        _h.Telegram.OnPublish = () => NetworkOutcome<PublishedItem>.Fail(NetworkErrorKind.Rejected, "no");
        _h.Stories.Story = _h.Stories.Story! with { Revision = "1700009999" };
        await _h.StoryEvents.PublishedAsync(Event(2), default);
        var second = (await PostsAsync()).Last();
        await _h.SchedulePost().Handle(new SchedulePostCommand(second.Id, _h.Clock.Now.AddMinutes(1)), default);
        _h.Clock.Advance(TimeSpan.FromHours(1));
        await _h.Runner.RunDueAsync("replica-a", default);
        Assert.Equal(SocialPostState.Failed, (await _h.Context.Posts.AsNoTracking().SingleAsync(p => p.Id == second.Id)).State);
    }

    [Fact]
    public async Task A_scheduler_run_of_an_account_the_person_may_no_longer_post_to_fails_the_post_without_sending()
    {
        var (account, _) = await RuleAsync();
        await _h.StoryEvents.PublishedAsync(Event(), default);
        var draft = Assert.Single(await PostsAsync());
        await _h.SchedulePost().Handle(new SchedulePostCommand(draft.Id, _h.Clock.Now.AddMinutes(1)), default);
        await OnlyAsync(account, "user-1"); // the poster list is narrowed after the post was scheduled
        var row = await _h.Context.Posts.SingleAsync();
        typeof(SocialPost).GetProperty(nameof(SocialPost.CreatedBy))!.SetValue(row, "someone-removed");
        await _h.Context.SaveChangesAsync();
        _h.Clock.Advance(TimeSpan.FromMinutes(2));

        await _h.Runner.RunDueAsync("replica-a", default);

        Assert.Equal(0, _h.Telegram.Publishes);
        Assert.Equal(SocialPostState.Failed, (await _h.Context.Posts.AsNoTracking().SingleAsync()).State);
    }

    [Fact]
    public async Task Rules_are_validated_listed_changed_and_deleted_and_every_change_is_audited()
    {
        var (account, rule) = await RuleAsync();

        var bad = await _h.CreateRule().Handle(new CreateRuleCommand(new RuleInput("", account.Id, true, null, null, null, null)), default);
        var noTitle = await _h.CreateRule().Handle(new CreateRuleCommand(new RuleInput("x", account.Id, true, null, null, null, "fixed")), default);
        var noAccount = await _h.CreateRule().Handle(new CreateRuleCommand(new RuleInput("x", Guid.NewGuid(), true, null, null, null, null)), default);
        Assert.All(new[] { bad.Status, noTitle.Status, noAccount.Status }, s => Assert.Equal(ResultStatus.Invalid, s));

        var changed = await _h.UpdateRule().Handle(new UpdateRuleCommand(rule.Id, new RuleInput("أخبار", account.Id, false, ["ar", "en"], null, ["c1"], "{title}")), default);
        Assert.False(changed.Value.Enabled);
        Assert.Equal(["ar", "en"], changed.Value.Cultures);

        var deleted = await _h.DeleteRule().Handle(new DeleteRuleCommand(rule.Id), default);
        Assert.True(deleted.IsSuccess);
        Assert.Equal(ResultStatus.NotFound, (await _h.DeleteRule().Handle(new DeleteRuleCommand(rule.Id), default)).Status);
        var actions = (await _h.Context.Audit.ToListAsync()).Select(a => a.Action).ToList();
        Assert.Contains("rule.created", actions);
        Assert.Contains("rule.changed", actions);
        Assert.Contains("rule.deleted", actions);
    }
}
