namespace soft.square.net.Module.Social.Model;

/// <summary>The Post now page's language list.</summary>
public static class LanguageList
{
    /// <summary>
    /// The story's languages in the server's order (its own first), with the shown one added at the end if missing. The order
    /// must not depend on the shown language: options that swap places leave the browser showing the other one as selected.
    /// </summary>
    public static IReadOnlyList<string> Choices(IEnumerable<string> storyLanguages, string shown) =>
        [.. storyLanguages.Append(shown).Where(l => l.Length > 0).Distinct()];
}
