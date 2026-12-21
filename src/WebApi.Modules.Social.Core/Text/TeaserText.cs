using System.Globalization;
using System.Text;

namespace soft.square.net.WebApi.Modules.Social.Core.Text;

/// <summary>
/// Teaser texts for the networks, safe for right-to-left. Counting is by Unicode code point (never <c>string.Length</c>,
/// which counts UTF-16 units: an emoji is two of them) and cutting is by user-perceived character, so a cut never splits
/// a letter from its marks. A network with weighted counting (X: URLs and some scripts count differently) gets its own
/// counter when it is added; nothing here pretends to be that.
/// </summary>
public static class TeaserText
{
    public const char FirstStrongIsolate = '\u2068';
    public const char PopDirectionalIsolate = '\u2069';
    private const char Ellipsis = '…';

    /// <summary>Characters in the text, by Unicode code point.</summary>
    public static int Count(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var n = 0;
        foreach (var _ in text.EnumerateRunes()) n++;
        return n;
    }

    /// <summary>
    /// The story's title as the first line of a post: whitespace collapsed, direction overrides and embeddings removed
    /// (they can reorder what follows), and wrapped in a first-strong isolate when it mixes right-to-left and
    /// left-to-right letters (an Arabic title with an English name), so the post's own order does not bleed into it.
    /// </summary>
    public static string FromTitle(string? title)
    {
        var clean = Clean(title);
        return clean.Length > 0 && MixesDirections(clean) ? FirstStrongIsolate + clean + PopDirectionalIsolate : clean;
    }

    /// <summary>
    /// Cuts <paramref name="text"/> to at most <paramref name="max"/> code points (the ellipsis included), at a
    /// user-perceived character, and closes an isolate the cut left open.
    /// </summary>
    public static string Truncate(string text, int max)
    {
        if (max <= 0) return "";
        if (Count(text) <= max) return text;
        var elements = StringInfo.GetTextElementEnumerator(text);
        var sb = new StringBuilder();
        var used = 0;
        var open = 0;
        while (elements.MoveNext())
        {
            var element = (string)elements.Current;
            var size = Count(element);
            if (used + size > max - 1 - open - (IsOpener(element) ? 1 : 0)) break;
            sb.Append(element);
            used += size;
            if (IsOpener(element)) open++;
            else if (element.Length == 1 && element[0] == PopDirectionalIsolate && open > 0) open--;
        }
        sb.Append(Ellipsis);
        for (; open > 0; open--) sb.Append(PopDirectionalIsolate);
        return sb.ToString();
    }

    private static bool IsOpener(string element) => element.Length == 1 && element[0] is '\u2066' or '\u2067' or '\u2068';

    private static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder(text.Length);
        var space = false;
        foreach (var rune in text.Trim().EnumerateRunes())
        {
            var v = rune.Value;
            if (v is >= 0x202A and <= 0x202E) continue; // embeddings and overrides
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune)) { space = true; continue; }
            if (space && sb.Length > 0) sb.Append(' ');
            space = false;
            sb.Append(rune.ToString());
        }
        return sb.ToString();
    }

    private static bool MixesDirections(string text)
    {
        bool rtl = false, ltr = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (!Rune.IsLetter(rune)) continue;
            if (IsRightToLeft(rune.Value)) rtl = true; else ltr = true;
            if (rtl && ltr) return true;
        }
        return false;
    }

    private static bool IsRightToLeft(int v) =>
        v is >= 0x0590 and <= 0x08FF or >= 0xFB1D and <= 0xFDFF or >= 0xFE70 and <= 0xFEFF or >= 0x10800 and <= 0x10FFF or >= 0x1E800 and <= 0x1EFFF;
}
