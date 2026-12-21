namespace soft.square.net.WebApi.Modules.Social.Core;

/// <summary>The networks the module can post to (the keys providers answer to). YouTube uploads videos (S4).</summary>
public static class SocialNetworkKeys
{
    public const string Telegram = "telegram";
    public const string Facebook = "facebook";
    public const string YouTube = "youtube";
    public const string X = "x";
    public const string Instagram = "instagram";

    public static IReadOnlyList<string> All { get; } = [Telegram, Facebook, YouTube, X, Instagram];

    public static bool IsKnown(string? key) => key is not null && All.Contains(key, StringComparer.Ordinal);
}
