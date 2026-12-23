namespace soft.square.net.WebApi.Modules.Social.Core.Text;

/// <summary>
/// The final score of a match as text for a post, safe for right-to-left. Digits in an Arabic line are reordered by the bidi rules
/// ("2 - 1" between Arabic names would read "1 - 2"), so each score sits in a left-to-right isolate; the team names are
/// <see cref="TeaserText.FromTitle"/> (isolated only when they mix scripts).
/// </summary>
public static class ScoreText
{
    private const char LeftToRightIsolate = '\u2066';
    private const char PopDirectionalIsolate = '\u2069';

    /// <summary>"2 - 1", then "(4 - 3 pens)" after a shoot-out and "(a.e.t.)" after extra time, in the language (Arabic or English).</summary>
    public static string Score(int home, int away, int? homePenalties, int? awayPenalties, bool extraTime, string culture)
    {
        var arabic = culture.StartsWith("ar", StringComparison.OrdinalIgnoreCase);
        var text = Ltr($"{home} - {away}");
        if (extraTime) text += arabic ? " (بعد الوقت الإضافي)" : " (a.e.t.)";
        if (homePenalties is { } hp && awayPenalties is { } ap) text += $" ({Ltr($"{hp} - {ap}")} {(arabic ? "بركلات الترجيح" : "pens")})";
        return text;
    }

    /// <summary>The template with <c>{home}</c>, <c>{away}</c> and <c>{score}</c> filled in.</summary>
    public static string Render(string template, string home, string away, string score) =>
        template.Replace("{home}", TeaserText.FromTitle(home), StringComparison.Ordinal)
                .Replace("{away}", TeaserText.FromTitle(away), StringComparison.Ordinal)
                .Replace("{score}", score, StringComparison.Ordinal).Trim();

    private static string Ltr(string value) => LeftToRightIsolate + value + PopDirectionalIsolate;
}
