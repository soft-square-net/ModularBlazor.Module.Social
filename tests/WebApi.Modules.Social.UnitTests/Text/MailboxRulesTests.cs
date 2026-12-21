using soft.square.net.WebApi.Modules.Social.Core;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Text;

public class MailboxRulesTests
{
    [Theory]
    [InlineData("press@example.com", true)]
    [InlineData("a.b+c@sub.example.org", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("press@example", false)]
    [InlineData("press@.com", false)]
    [InlineData("press@example..com", false)]
    [InlineData("Press <press@example.com>", false)]
    [InlineData("a@example.com;b@example.com", false)]
    public void IsValid_accepts_one_plain_address(string? value, bool expected) => Assert.Equal(expected, MailboxRules.IsValid(value));
}
