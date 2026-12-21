namespace soft.square.net.WebApi.Modules.Social.Core;

/// <summary>The networks the module can post to (the keys providers answer to). YouTube follows in a later phase.</summary>
public static class SocialNetworkKeys
{
    public const string Telegram = "telegram";
    public const string Facebook = "facebook";

    public static IReadOnlyList<string> All { get; } = [Telegram, Facebook];

    public static bool IsKnown(string? key) => key is not null && All.Contains(key, StringComparer.Ordinal);
}
