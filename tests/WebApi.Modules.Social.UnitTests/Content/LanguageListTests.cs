using soft.square.net.Module.Social.Model;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Content;

public class LanguageListTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void The_order_does_not_change_with_the_shown_language(string shown) =>
        LanguageList.Choices(["en", "ar"], shown).ShouldBe(["en", "ar"]);

    [Fact]
    public void A_shown_language_the_story_does_not_list_comes_last() =>
        LanguageList.Choices(["en"], "ar-EG").ShouldBe(["en", "ar-EG"]);
}
