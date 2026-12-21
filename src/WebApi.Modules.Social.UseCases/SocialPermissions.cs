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

    /// <summary>Change the platform apps' settings (the contact mailbox the Meta and Google reviewers write to).</summary>
    /// <summary>Create, change and delete the rules that turn published stories into drafts for an account.</summary>
    public const string RulesManage = "social.rules.manage";
    /// <summary>Approve or reject a post that waits for approval (decided in the workflow's question, in the story's unit).</summary>
    public const string PostsApprove = "social.posts.approve";
    /// <summary>The permission of the workflow identity that sends the approval workflow's commands.</summary>
    public const string WorkflowCommand = "social.workflow.command";
    public const string SettingsManage = "social.settings.manage";
    /// <summary>Read the embed links and snippets of the videos posted to YouTube (other modules read them to show a story's video).</summary>
    /// <summary>Read the numbers (views, likes, shares, comment counts) the networks gave for the posts, and the story totals.</summary>
    public const string StatsRead = "social.stats.read";
    /// <summary>Read the comments of the posts (they hold the commenters' display names: personal data).</summary>
    public const string CommentsRead = "social.comments.read";
    public const string EmbedsRead = "social.embeds.read";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        // Moves secrets (it stores the tokens that post for the tenant): never held while someone acts as another user.
        new(AccountsManage, "Connect and disconnect the tenant's social accounts, and choose who may post to each.") { BlockedWhileActing = true },
        new(Publish, "Post a published story to the social accounts one is allowed on, and delete such a post."),
        new(AnalyticsRead, "Read the history of social posts and how they did."),
        // Who the app reviewers write to: changes how the platform is reached, so never while acting as someone else.
        new(SettingsManage, "Change the social module's platform settings: the contact mailbox of the Meta and Google app reviews.") { BlockedWhileActing = true },
        new(PostsApprove, "Approve or reject the social posts that wait for approval, in the units one is allowed in."),
        new(WorkflowCommand, "The approval workflow's identity: starts and answers the approval of social posts. Granted to the workflow service, never to a person.") { BlockedWhileActing = true },
        new(RulesManage, "Choose which published stories become drafts for which social account, in which language, and with which text template."),
        new(StatsRead, "Read the numbers the social networks gave for the posts, and the totals per story."),
        new(CommentsRead, "Read the comments of the social posts, with the display names the networks gave. Personal data: grant it narrowly."),
        new(EmbedsRead, "Read the embed address and snippet of the videos the social module posted to YouTube."),
        new(SettingsRead, "Read the social module's settings: which networks are available and whether the organisation's legal data is complete.")
    ];
}
