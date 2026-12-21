namespace soft.square.net.WebApi.Modules.Social.UseCases;

/// <summary>
/// The module's permissions, named <c>social.&lt;action&gt;</c>. Declare every permission the module uses (the manifest
/// lists <see cref="All"/>); activation fails on an undeclared one. Admins grant them per tenant.
/// </summary>
public static class SocialPermissions
{
    /// <summary>Connect and disconnect accounts, and say who may post to each.</summary>
    public const string AccountsManage = "social.accounts.manage";
    /// <summary>Post a story to the accounts one is allowed on, and take such a post down again.</summary>
    public const string Publish = "social.publish";
    /// <summary>Read how the posts did (the history in S1; the statistics and comments later).</summary>
    public const string AnalyticsRead = "social.analytics.read";
    /// <summary>Read the module's settings and readiness: the legal-entity check, the networks the platform offers.</summary>
    public const string SettingsRead = "social.settings.read";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        // Moves secrets (it stores the tokens that post for the tenant): never held while someone acts as another user.
        new(AccountsManage, "Connect and disconnect the tenant's social accounts, and choose who may post to each.") { BlockedWhileActing = true },
        new(Publish, "Post a published story to the social accounts one is allowed on, and delete such a post."),
        new(AnalyticsRead, "Read the history of social posts and how they did."),
        new(SettingsRead, "Read the social module's settings: which networks are available and whether the organisation's legal data is complete.")
    ];
}
