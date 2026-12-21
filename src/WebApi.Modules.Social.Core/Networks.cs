namespace soft.square.net.WebApi.Modules.Social.Core;

/// <summary>The networks the module can post to (the keys providers answer to). YouTube uploads videos (S4).</summary>
public static class SocialNetworkKeys
{
    public const string Telegram = "telegram";
    public const string Facebook = "facebook";
    public const string YouTube = "youtube";
    public const string X = "x";
    public const string Instagram = "instagram";
    public const string LinkedIn = "linkedin";
    public const string TikTok = "tiktok";

    public static IReadOnlyList<string> All { get; } = [Telegram, Facebook, YouTube, X, Instagram, LinkedIn, TikTok];

    /// <summary>Networks whose post is a video file (the video drafts, the Videos page).</summary>
    public static bool IsVideo(string? key) => key is YouTube or TikTok;

    /// <summary>Networks a tenant may register its own app for (OAuth with a client id and secret).</summary>
    public static bool TakesOwnApp(string? key) => key is YouTube or X or LinkedIn or TikTok;

    public static bool IsKnown(string? key) => key is not null && All.Contains(key, StringComparer.Ordinal);
}
