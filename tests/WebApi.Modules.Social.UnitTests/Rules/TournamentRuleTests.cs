using soft.square.net.WebApi.Modules.Social.Core.Rules;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Social.UseCases.Events;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Rules;

public class TournamentRuleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 0, 0, 0, TimeSpan.Zero);
    private static SocialRule Make(int? tournament = 7, string? template = null, bool enabled = true, string? source = RuleSources.Tournament) =>
        SocialRule.Create("نتائج", Guid.NewGuid(), enabled, ["ar"], ["/org/news"], ["c1"], template, "u", Now, true, false, source, tournament);

    [Fact]
    public void MatchesOnlyItsOwnTournamentWhileOn()
    {
        Make().Matches(new MatchFacts(7, 1)).ShouldBeTrue();
        Make().Matches(new MatchFacts(8, 1)).ShouldBeFalse();
        Make(enabled: false).Matches(new MatchFacts(7, 1)).ShouldBeFalse();
    }

    [Fact]
    public void AnEmptyTournamentIsRefused()
    {
        Should.Throw<DomainException>(() => Make(tournament: null));
        Should.Throw<DomainException>(() => Make(tournament: 0));
    }

    [Fact]
    public void ItNeedsScoreInTheTemplateAndDefaultsToHomeScoreAway()
    {
        Should.Throw<DomainException>(() => Make(template: "{home} {away}"));
        Make().TextTemplate.ShouldBe("{home} {score} {away}");
    }

    [Fact]
    public void AStoryRuleHasNoTournamentAndNeverMatchesAResult()
    {
        Should.Throw<DomainException>(() => Make(source: null, tournament: 7));
        var story = Make(source: null, tournament: null);
        story.Source.ShouldBe(RuleSources.Story);
        story.Matches(new MatchFacts(7, 1)).ShouldBeFalse();
    }

    [Fact]
    public void ATournamentRuleNeverMatchesAStoryAndKeepsNoSectionsOrCategories()
    {
        var rule = Make();
        rule.Matches(new StoryFacts("s1", ["ar"], ["c1"], "/org/news", null)).ShouldBeFalse();
        rule.SectionList.ShouldBeEmpty();
        rule.CategoryList.ShouldBeEmpty();
        rule.TournamentCulture.ShouldBe("ar");
    }

    [Fact]
    public void AnUnknownSourceIsRefused() => Should.Throw<DomainException>(() => Make(source: "match"));
}

public class ScoreTextTests
{
    [Fact]
    public void TheScoreIsALeftToRightIsolateSoDigitsKeepTheirOrderBetweenArabicNames() =>
        ScoreText.Render("{home} {score} {away}", "الأهلي", "الزمالك", ScoreText.Score(2, 1, null, null, false, "ar"))
            .ShouldBe("الأهلي \u20662 - 1\u2069 الزمالك");

    [Fact]
    public void ExtraTimeAndPenaltiesAreWrittenInTheLanguage()
    {
        ScoreText.Score(1, 1, 4, 3, true, "ar").ShouldBe("\u20661 - 1\u2069 (بعد الوقت الإضافي) (\u20664 - 3\u2069 بركلات الترجيح)");
        ScoreText.Score(1, 1, 4, 3, true, "en").ShouldBe("\u20661 - 1\u2069 (a.e.t.) (\u20664 - 3\u2069 pens)");
    }

    [Fact]
    public void ANameThatMixesScriptsIsIsolated() =>
        ScoreText.Render("{home} {score} {away}", "نادي ABC", "الزمالك", "S").ShouldBe("\u2068نادي ABC\u2069 S الزمالك");

    [Fact]
    public void TheRevisionChangesWithTheScoreNotWithARepeat()
    {
        var a = new MatchResultData(1, 1, 1, 1, 2, 2, 1, null, null);
        TournamentEventsService.RevisionOf(a).ShouldBe(TournamentEventsService.RevisionOf(a with { }));
        TournamentEventsService.RevisionOf(a).ShouldNotBe(TournamentEventsService.RevisionOf(a with { HomeScore = 3 }));
        TournamentEventsService.RevisionOf(a).ShouldNotBe(TournamentEventsService.RevisionOf(a with { HomePenalties = 4, AwayPenalties = 3 }));
    }
}

public class TournamentPageParsingTests
{
    [Fact]
    public void The_link_is_the_matchs_own_page_and_the_tournaments_page_without_a_number()
    {
        TournamentEventsService.MatchPath("AR", new MatchResultData(1, 5, 7, 1, 2, 2, 1, null, null)).ShouldBe("/ar/tournaments/1/matches/7");
        TournamentEventsService.MatchPath("en", new MatchResultData(1, 5, 0, 1, 2, 2, 1, null, null)).ShouldBe("/en/tournaments/1");
    }

    // The teams section of GET /api/tournament/public/tournaments/1?lang=ar, as the Arabic demo answers it.
    private const string TeamsSection =
        "<section class=\"tournament-teams\" data-section=\"teams\"><h2>الفرق</h2><ul><li data-team=\"1\"><bdi>الأهلي</bdi></li><li data-team=\"2\"><bdi>الزمالك</bdi></li>" +
        "<li data-team=\"3\"><bdi>بيراميدز</bdi></li><li data-team=\"4\"><bdi>R&amp;B FC</bdi></li></ul></section>";

    [Fact]
    public void TeamNamesAreReadByTeamId()
    {
        var teams = TournamentPublicSource.Teams(TeamsSection);
        teams.Count.ShouldBe(4);
        teams[1].ShouldBe("الأهلي");
        teams[4].ShouldBe("R&B FC");
    }

    [Fact]
    public void NoTeamsSectionIsNoTeams() => TournamentPublicSource.Teams("").ShouldBeEmpty();
}
