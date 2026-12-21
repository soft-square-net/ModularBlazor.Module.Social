namespace soft.square.net.WebApi.Modules.Social.Core.Text;

/// <summary>
/// How X counts a post, in ONE place (everything that shows or checks X's length goes through here).
/// X's rule as this module understands it (<b>unverified</b>, from X's "counting characters" documentation; check it before relying on it):
/// the limit is 280 <em>weighted</em> units; a character in the ranges U+0000–U+10FF, U+2000–U+200D, U+2010–U+201F and U+2032–U+2037 weighs 1,
/// every other character weighs 2 (so Arabic letters, U+0600–U+06FF, which lie inside the first range, weigh 1 and a post can hold about 280 of them, while emoji and CJK weigh 2); every URL weighs a fixed
/// 23 whatever its length (X shortens it); a line break weighs 1.
/// </summary>
public static class XTextCounter
{
    public const int Limit = 280;
    public const int UrlWeight = 23;

    public static int Weight(int codePoint) => codePoint switch
    {
        <= 0x10FF => 1,
        >= 0x2000 and <= 0x200D => 1,
        >= 0x2010 and <= 0x201F => 1,
        >= 0x2032 and <= 0x2037 => 1,
        _ => 2
    };

    /// <summary>The weighted length of the text; each http(s) address in it counts <see cref="UrlWeight"/>.</summary>
    public static int Count(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var total = 0;
        var i = 0;
        while (i < text.Length)
        {
            if (IsUrlStart(text, i))
            {
                var end = i;
                while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
                total += UrlWeight;
                i = end;
                continue;
            }
            var cp = char.ConvertToUtf32(text, i);
            total += Weight(cp);
            i += char.IsSurrogatePair(text, i) ? 2 : 1;
        }
        return total;
    }

    /// <summary>What the module sends: the text, then the link on its own line (one line break and one URL).</summary>
    public static int Measure(string text, string linkUrl) => Count(text) + (string.IsNullOrEmpty(linkUrl) ? 0 : 1 + UrlWeight);

    private static bool IsUrlStart(string text, int i) =>
        (text[i] is 'h' or 'H') && (i == 0 || char.IsWhiteSpace(text[i - 1])) &&
        (text.AsSpan(i).StartsWith("http://", StringComparison.OrdinalIgnoreCase) || text.AsSpan(i).StartsWith("https://", StringComparison.OrdinalIgnoreCase));
}
