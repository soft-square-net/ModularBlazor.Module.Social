using System.Text;
using soft.square.net.WebApi.Modules.Social.Core.Posts;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Approval;

/// <summary>
/// The reason an approver typed when rejecting a post (the Ask user step's <c>reason</c> field, which the engine sends as <c>input.reason</c>). It is kept as plain
/// text: control characters go, it is trimmed and cut to <see cref="SocialPost.ReasonLength"/> characters, and when nothing is left the fixed text is used. Nothing
/// is HTML-encoded here; the pages show it as text (Razor encodes), so a reason like <c>&lt;b&gt;</c> is shown as typed, never as markup.
/// </summary>
public static class RejectionReasons
{
    /// <summary>What the post says when the approver typed nothing usable (the text the workflow used to carry for every rejection).</summary>
    public const string Fallback = "رفض الموافق المنشور وأعاده مسودة. The approver rejected the post and sent it back as a draft.";

    public static string Clean(string? typed)
    {
        if (string.IsNullOrWhiteSpace(typed)) return Fallback;
        var text = new StringBuilder(typed.Length);
        foreach (var c in typed)
            if (c is '\n' or '\t' || !char.IsControl(c)) text.Append(c);
        var clean = text.ToString().Trim();
        if (clean.Length > SocialPost.ReasonLength)
        {
            var cut = SocialPost.ReasonLength;
            if (char.IsHighSurrogate(clean[cut - 1])) cut--; // never half of a pair
            clean = clean[..cut].TrimEnd();
        }
        return clean.Length == 0 ? Fallback : clean;
    }
}
