using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Rules;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Events;
using soft.square.net.WebApi.Modules.Social.UseCases.Rules;

namespace soft.square.net.WebApi.Modules.Social.IntegrationTests.UseCases;

public class TournamentResultTests : IDisposable
{
    private readonly Harness _h = new();
    public void Dispose() => _h.Dispose();

    private static readonly DateTimeOffset T0 = new(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);

    private static MatchResultData Result(int home = 2, int away = 1, int matchId = 1, int tournament = 1, int? hp = null, int? ap = null, bool et = false, int homeTeam = 1, int awayTeam = 2) =>
        new(tournament, matchId, matchId, homeTeam, awayTeam, home, away, hp, ap, et);

    private async Task<(Core.Accounts.SocialAccount Account, RuleDto Rule)> RuleAsync(int tournament = 1, string? template = null, string culture = "ar", bool enabled = true, bool approval = false)
    {
        await _h.SetMailboxAsync();
        var account = await _h.ConnectedTelegramAsync();
        var rule = await _h.CreateRule().Handle(new CreateRuleCommand(new RuleInput("نتائج الدوري", account.Id, enabled, [culture], null, null, template, approval, false, RuleSources.Tournament, tournament)), default);
        Assert.True(rule.IsSuccess, string.Join(";", rule.ValidationErrors.Select(e => e.ErrorMessage)));
        return (account, rule.Value);
    }

    private Task<List<SocialPost>> PostsAsync() => _h.Context.Posts.OrderBy(p => p.CreatedAt).ToListAsync();

    [Fact]
    public async Task A_recorded_result_makes_a_draft_with_the_final_score_and_a_link_to_the_match_on_the_public_tournament_page()
    {
        var (account, rule) = await RuleAsync();

        Assert.Equal(1, await _h.TournamentEvents.RecordedAsync(Result(), T0, default));

        var post = Assert.Single(await PostsAsync());
        Assert.Equal(SocialPostState.Draft, post.State);
        Assert.Equal("الأهلي \u20662 - 1\u2069 الزمالك", post.Text);
        Assert.Equal("https://news.test/ar/tournaments/1/matches/1?utm_source=telegram&utm_medium=social&utm_campaign=newsroom", post.LinkUrl);
        Assert.Equal("match:1:1", post.StoryId);
        Assert.Equal(rule.Id, post.RuleId);
        Assert.Equal(account.Id, post.AccountId);
        Assert.Equal(0, _h.Telegram.Publishes);
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == "post.drafted");
    }

    [Fact]
    public async Task A_rule_of_another_tournament_a_disabled_rule_and_a_story_rule_make_nothing()
    {
        await RuleAsync(tournament: 2);
        await RuleAsync(tournament: 1, enabled: false);

        Assert.Equal(0, await _h.TournamentEvents.RecordedAsync(Result(), T0, default));
        Assert.Empty(await PostsAsync());
    }

    [Fact]
    public async Task The_same_result_again_makes_no_second_draft_and_flags_nothing()
    {
        await RuleAsync();
        await _h.TournamentEvents.RecordedAsync(Result(), T0, default);

        Assert.Equal(0, await _h.TournamentEvents.RecordedAsync(Result(), T0.AddMinutes(1), default));

        var post = Assert.Single(await PostsAsync());
        Assert.Null(post.StoryChangedAt);
    }

    [Fact]
    public async Task A_corrected_result_makes_a_new_draft_and_flags_the_unsent_old_one_deleting_nothing()
    {
        await RuleAsync();
        await _h.TournamentEvents.RecordedAsync(Result(2, 1), T0, default);

        Assert.Equal(1, await _h.TournamentEvents.RecordedAsync(Result(3, 1), T0.AddMinutes(5), default));

        var posts = await PostsAsync();
        Assert.Equal(2, posts.Count);
        Assert.NotNull(posts[0].StoryChangedAt);          // the old score: check it again
        Assert.Null(posts[1].StoryChangedAt);             // the new one is current
        Assert.Contains("3 - 1", posts[1].Text);
        Assert.All(posts, p => Assert.Equal(SocialPostState.Draft, p.State));
        Assert.Equal(0, _h.Telegram.Publishes);
    }

    [Fact]
    public async Task A_cleared_result_flags_every_post_of_the_match_and_keeps_them()
    {
        await RuleAsync();
        await _h.TournamentEvents.RecordedAsync(Result(), T0, default);

        Assert.Equal(1, await _h.TournamentEvents.ClearedAsync(Result() with { HomeScore = null, AwayScore = null }, T0.AddMinutes(5), default));

        var post = Assert.Single(await PostsAsync());
        Assert.NotNull(post.UnpublishedAt);
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == "post.story-unpublished");
    }

    [Fact]
    public async Task An_old_event_that_arrives_late_is_dropped()
    {
        await RuleAsync();
        await _h.TournamentEvents.RecordedAsync(Result(), T0.AddMinutes(10), default);

        Assert.Equal(0, await _h.TournamentEvents.ClearedAsync(Result() with { HomeScore = null, AwayScore = null }, T0, default));
    }

    [Fact]
    public async Task A_tournament_that_is_not_published_makes_no_draft_and_the_skip_is_in_the_audit_trail()
    {
        await RuleAsync();
        _h.Tournaments.Tournament = null;

        Assert.Equal(0, await _h.TournamentEvents.RecordedAsync(Result(), T0, default));

        Assert.Empty(await PostsAsync());
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == "rule.skipped" && a.Detail!.Contains("not published"));
    }

    [Theory]
    [InlineData(9, 2)] // home team unknown to the page
    [InlineData(1, 9)]
    public async Task A_match_whose_teams_have_no_name_makes_no_draft_and_the_skip_is_in_the_audit_trail(int homeTeam, int awayTeam)
    {
        await RuleAsync();

        Assert.Equal(0, await _h.TournamentEvents.RecordedAsync(Result(homeTeam: homeTeam, awayTeam: awayTeam), T0, default));

        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == "rule.skipped" && a.Detail!.Contains("team names"));
    }

    [Fact]
    public async Task An_event_without_a_score_is_not_a_result()
    {
        await RuleAsync();

        Assert.Equal(0, await _h.TournamentEvents.RecordedAsync(Result() with { HomeScore = null }, T0, default));
    }

    [Fact]
    public async Task The_template_is_filled_for_a_score_with_extra_time_and_penalties()
    {
        await RuleAsync(template: "⚽ {home} ضد {away}: {score}");

        await _h.TournamentEvents.RecordedAsync(Result(homeTeam: 1, awayTeam: 3, hp: 4, ap: 3, et: true), T0, default);

        Assert.Equal("⚽ الأهلي ضد Pyramids FC: \u20662 - 1\u2069 (بعد الوقت الإضافي) (\u20664 - 3\u2069 بركلات الترجيح)", Assert.Single(await PostsAsync()).Text);
    }

    [Fact]
    public async Task An_english_rule_asks_for_english_names_and_links_the_english_page()
    {
        await RuleAsync(culture: "en");

        await _h.TournamentEvents.RecordedAsync(Result(), T0, default);

        Assert.Equal((1, "en"), Assert.Single(_h.Tournaments.Asked));
        Assert.StartsWith("https://news.test/en/tournaments/1", Assert.Single(await PostsAsync()).LinkUrl);
    }

    [Fact]
    public async Task A_tournament_rule_needs_one_tournament_and_a_score_in_the_template()
    {
        await _h.SetMailboxAsync();
        var account = await _h.ConnectedTelegramAsync();

        var none = await _h.CreateRule().Handle(new CreateRuleCommand(new RuleInput("x", account.Id, true, ["ar"], null, null, null, false, false, RuleSources.Tournament, null)), default);
        var noScore = await _h.CreateRule().Handle(new CreateRuleCommand(new RuleInput("x", account.Id, true, ["ar"], null, null, "{home} {away}", false, false, RuleSources.Tournament, 1)), default);
        var story = await _h.CreateRule().Handle(new CreateRuleCommand(new RuleInput("x", account.Id, true, ["ar"], null, null, "{title}", false, false, null, 1)), default);

        Assert.False(none.IsSuccess);
        Assert.False(noScore.IsSuccess);
        Assert.False(story.IsSuccess);
    }

    [Fact]
    public async Task A_story_event_never_uses_a_tournament_rule()
    {
        await RuleAsync();

        Assert.Equal(0, await _h.StoryEvents.PublishedAsync(new StoryEventData("story1", 1, "article", ["c1"], "/org/news", ["ar"]), default));
        Assert.Empty(await PostsAsync());
    }
}
