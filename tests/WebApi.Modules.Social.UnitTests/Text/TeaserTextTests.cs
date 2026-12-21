using soft.square.net.WebApi.Modules.Social.Core.Text;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Text;

public class TeaserTextTests
{
    private const string Fsi = "\u2068", Pdi = "\u2069";

    [Fact]
    public void CountsCodePointsNotUtf16Units()
    {
        var text = "خبر 😀"; // 3 Arabic letters, a space, one emoji (two UTF-16 units)
        text.Length.ShouldBe(6);
        TeaserText.Count(text).ShouldBe(5);
        TeaserText.Count(null).ShouldBe(0);
    }

    [Fact]
    public void AnArabicTitleStaysAsItIs()
    {
        TeaserText.FromTitle("  وزير   الخارجية يصل إلى القاهرة ").ShouldBe("وزير الخارجية يصل إلى القاهرة");
    }

    [Fact]
    public void AnArabicTitleWithAnEnglishNameIsIsolated()
    {
        TeaserText.FromTitle("لقاء مع Elon Musk في القاهرة").ShouldBe(Fsi + "لقاء مع Elon Musk في القاهرة" + Pdi);
    }

    [Fact]
    public void AnEnglishTitleIsNotWrapped()
    {
        TeaserText.FromTitle("Minister arrives in Cairo").ShouldBe("Minister arrives in Cairo");
    }

    [Fact]
    public void DirectionOverridesAreRemoved()
    {
        // U+202E (right-to-left override) would reorder everything after it in the post.
        TeaserText.FromTitle("Title \u202Eevil").ShouldBe("Title evil");
    }

    [Fact]
    public void TruncatingNeverSplitsALetterFromItsMarksOrAnEmoji()
    {
        var text = "ab" + "e\u0301" + "😀😀"; // e + combining acute is one user-perceived character
        var cut = TeaserText.Truncate(text, 4);
        TeaserText.Count(cut).ShouldBeLessThanOrEqualTo(4);
        cut.ShouldEndWith("…");
        cut.ShouldBe("ab" + "…"); // the next element (é, two code points) would not fit with the ellipsis
    }

    [Fact]
    public void TruncatingClosesAnIsolateItLeftOpen()
    {
        var title = TeaserText.FromTitle("لقاء مع Elon Musk في القاهرة اليوم");
        var cut = TeaserText.Truncate(title, 12);
        TeaserText.Count(cut).ShouldBeLessThanOrEqualTo(12);
        cut.Count(c => c.ToString() == Fsi).ShouldBe(cut.Count(c => c.ToString() == Pdi));
    }

    [Fact]
    public void ShortTextIsNotTouched() => TeaserText.Truncate("short", 100).ShouldBe("short");

    [Fact]
    public void PkceChallengeIsTheS256OfTheVerifier()
    {
        // The example of RFC 7636 appendix B.
        Pkce.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk").ShouldBe("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM");
        var verifier = Pkce.NewVerifier();
        verifier.Length.ShouldBeInRange(43, 128);
        Pkce.RandomToken().ShouldNotBe(Pkce.RandomToken());
    }
}
