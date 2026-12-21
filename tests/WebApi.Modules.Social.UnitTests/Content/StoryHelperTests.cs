using soft.square.net.WebApi.Modules.Social.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Social.UseCases.Posts;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Content;

public class StoryHelperTests
{
    [Theory]
    [InlineData("""<meta property="og:image" content="https://cdn.test/a.jpg">""", "https://cdn.test/a.jpg")]
    [InlineData("""<meta content="https://cdn.test/b.jpg" property='og:image' />""", "https://cdn.test/b.jpg")]
    [InlineData("""<meta property="og:image" content="/img/c.jpg?x=1&amp;y=2">""", "https://news.test/img/c.jpg?x=1&y=2")]
    [InlineData("""<meta property="og:image" content="javascript:alert(1)">""", null)]
    [InlineData("""<meta property="og:title" content="x">""", null)]
    [InlineData("<p>no head</p>", null)]
    public void OgImage_reads_the_lead_image(string html, string? expected) =>
        Assert.Equal(expected, ContentStorySource.OgImage(html, "https://news.test"));

    [Theory]
    [InlineData("https://news.test", "/ar/a/1", "https://news.test/ar/a/1")]
    [InlineData("https://news.test/", "ar/a/1", "https://news.test/ar/a/1")]
    [InlineData("", "/a", null)]
    [InlineData("ftp://x.test", "/a", null)]
    [InlineData("not a url", "/a", null)]
    public void Absolute_makes_the_story_address(string site, string path, string? expected) =>
        Assert.Equal(expected, StoryLinks.Absolute(site, path));
}
