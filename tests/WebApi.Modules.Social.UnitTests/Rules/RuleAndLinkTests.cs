using System.Text.Json;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Rules;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.UseCases.Events;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Rules;

public class UtmTests
{
    [Fact]
    public void AddsTheThreeTagsToAPlainLink() =>
        Utm.Add("https://news.test/ar/story1", "Telegram", "social", "newsroom")
            .ShouldBe("https://news.test/ar/story1?utm_source=telegram&utm_medium=social&utm_campaign=newsroom");

    [Fact]
    public void KeepsTheLinksOwnQueryAndAnyTagItAlreadyHas() =>
        Utm.Add("https://news.test/a?page=2&utm_source=editor", "facebook", "social", "newsroom")
            .ShouldBe("https://news.test/a?page=2&utm_source=editor&utm_medium=social&utm_campaign=newsroom");

    [Fact]
    public void ValuesAreCleanedAndEmptyOnesLeftOut()
    {
        Utm.Add("https://news.test/a", "Face Book!", "", "حملة").ShouldBe("https://news.test/a?utm_source=face-book-&utm_campaign=----");
        Utm.Clean("  A b_C-1 ").ShouldBe("a-b_c-1");
    }
}

public class SocialRuleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);
    private static SocialRule Rule(string[]? cultures = null, string[]? sections = null, string[]? categories = null, bool enabled = true, string? template = null) =>
        SocialRule.Create("أخبار", Guid.NewGuid(), enabled, cultures, sections, categories, template, "user-1", Now);
    private static StoryFacts Story(string unit = "/org/news/sports", string[]? categories = null, string[]? languages = null) =>
        new("s1", languages ?? ["ar", "en"], categories ?? ["c1"], unit, "article");

    [Fact]
    public void ARuleWithNoFiltersTakesEveryStory() => Rule().Matches(Story()).ShouldBeTrue();

    [Fact]
    public void ADisabledRuleMatchesNothing() => Rule(enabled: false).Matches(Story()).ShouldBeFalse();

    [Fact]
    public void SectionsMatchWholePathSegmentsOnly()
    {
        var rule = Rule(sections: ["/org/news"]);
        rule.Matches(Story("/org/news")).ShouldBeTrue();
        rule.Matches(Story("/org/news/sports")).ShouldBeTrue();
        rule.Matches(Story("/org/newsroom")).ShouldBeFalse();
        rule.Matches(Story("/org/other")).ShouldBeFalse();
        rule.Matches(Story() with { UnitPath = null }).ShouldBeFalse();
    }

    [Fact]
    public void CategoriesMatchWhenOneIsShared()
    {
        var rule = Rule(categories: ["c9", "c1"]);
        rule.Matches(Story(categories: ["c1"])).ShouldBeTrue();
        rule.Matches(Story(categories: ["c2"])).ShouldBeFalse();
    }

    [Fact]
    public void TheCulturePickedIsTheFirstOfTheRulesThatTheStoryHas()
    {
        Rule(cultures: ["fr", "en", "ar"]).PickCulture(["ar", "en"]).ShouldBe("en");
        Rule(cultures: ["fr"]).PickCulture(["ar", "en"]).ShouldBeNull();
        Rule().PickCulture(["ar", "en"]).ShouldBe("ar");
    }

    [Fact]
    public void TheTemplateNeedsTheTitleAndListsAreNormalised()
    {
        Should.Throw<DomainException>(() => Rule(template: "no title here"));
        var rule = Rule(cultures: [" AR ", "ar", "en"], sections: ["org/news/"]);
        rule.CultureList.ShouldBe(["ar", "en"]);
        rule.SectionList.ShouldBe(["/org/news"]);
        rule.TextTemplate.ShouldBe("{title}");
    }

    [Fact]
    public void TheTemplateIsFilledWithAnRtlSafeTitle()
    {
        StoryEventsService.RenderTemplate("🔴 {title}", "لقاء مع Elon Musk").ShouldBe("🔴 \u2068لقاء مع Elon Musk\u2069");
    }
}

public class PostLifecycleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);
    private static SocialPost Draft() => SocialPost.Draft("s1", "100", "ar", "telegram", Guid.NewGuid(), "نص", "https://news.test/a", null, Guid.NewGuid(), 3, Now);

    [Fact]
    public void ADraftIsNotSentAndKeepsTheRuleAndTheIdempotencyKey()
    {
        var post = Draft();
        post.State.ShouldBe(SocialPostState.Draft);
        post.Attempts.ShouldBe(0);
        post.Source.ShouldBe(PostSources.Rule);
        post.IdempotencyKey.ShouldBe(SocialPost.KeyOf("s1", "100", "telegram", post.AccountId));
    }

    [Fact]
    public void OnlyADuePostWithAFreeLeaseCanBeClaimedAndOnlyOnce()
    {
        var post = Draft();
        post.Schedule(Now.AddMinutes(10), "user-1", null);
        post.TryClaim("a", Now, Now.AddMinutes(2)).ShouldBeFalse(); // not due
        post.TryClaim("a", Now.AddMinutes(10), Now.AddMinutes(12)).ShouldBeTrue();
        post.TryClaim("b", Now.AddMinutes(11), Now.AddMinutes(13)).ShouldBeFalse(); // held by a
        post.TryClaim("b", Now.AddMinutes(13), Now.AddMinutes(15)).ShouldBeTrue(); // a's lease ran out
    }

    [Fact]
    public void AStaleEventIsDroppedAndANewerOneFlags()
    {
        var post = Draft(); // applied version 3
        post.NoteStoryEvent(StoryEventKinds.Unpublished, 3, Now).ShouldBeFalse();
        post.NoteStoryEvent(StoryEventKinds.Unpublished, 2, Now).ShouldBeFalse();
        post.UnpublishedAt.ShouldBeNull();
        post.NoteStoryEvent(StoryEventKinds.Unpublished, 4, Now).ShouldBeTrue();
        post.UnpublishedAt.ShouldBe(Now);
        post.State.ShouldBe(SocialPostState.Draft);
    }

    [Fact]
    public void UnpublishHoldsBackAScheduledPostButNeverDeletesAPostedOne()
    {
        var scheduled = Draft();
        scheduled.Schedule(Now.AddHours(1), "user-1", null);
        scheduled.NoteStoryEvent(StoryEventKinds.Unpublished, 9, Now);
        scheduled.State.ShouldBe(SocialPostState.Draft);
        scheduled.DueAt.ShouldBeNull();

        var posted = Draft();
        posted.Retry("نص", "https://news.test/a", null, "user-1", null);
        posted.MarkPosted("ext", null, Now);
        posted.NoteStoryEvent(StoryEventKinds.Unpublished, 9, Now);
        posted.State.ShouldBe(SocialPostState.Posted);
        posted.UnpublishedAt.ShouldNotBeNull();
    }

    [Fact]
    public void ARescheduledPostFreesItsLease()
    {
        var post = Draft();
        post.Schedule(Now, "user-1", null);
        post.TryClaim("a", Now, Now.AddMinutes(2)).ShouldBeTrue();
        post.BeginScheduledSend("a");
        post.Reschedule(Now.AddMinutes(5), "down");
        post.State.ShouldBe(SocialPostState.Scheduled);
        post.LeaseOwner.ShouldBeNull();
        post.DueAt.ShouldBe(Now.AddMinutes(5));
    }
}

public class StoryEventWireTests
{
    [Fact]
    public void ReadsTheFieldsSocialNeedsFromContentsCamelCaseData()
    {
        var json = """
            {"postId":7,"publicId":"p-1","version":4,"postKind":"article","categories":["c1","c2"],"unitPath":"/org/news","languages":["ar","en"],
             "title":"x","somethingNew":1}
            """;
        var data = JsonSerializer.Deserialize<StoryEventData>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        data.PublicId.ShouldBe("p-1");
        data.Version.ShouldBe(4);
        data.Categories.ShouldBe(["c1", "c2"]);
        data.UnitPath.ShouldBe("/org/news");
        data.Languages.ShouldBe(["ar", "en"]);
    }

    [Fact]
    public void TheSubscriptionsAreContentsThreeStoryEventsAndTournamentsTwoResultEvents()
    {
        SocialEvents.ContentTypes.ShouldBe(["content.post-published.v1", "content.post-updated.v1", "content.post-unpublished.v1"]);
        SocialEvents.Subscriptions.ShouldBe(["content.post-published.v1", "content.post-updated.v1", "content.post-unpublished.v1",
            "tournament.result-recorded.v1", "tournament.result-cleared.v1"]);
    }
}
