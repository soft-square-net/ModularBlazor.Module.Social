using soft.square.net.ModularBlazor.Abstractions;
using soft.square.net.ModularBlazor.Abstractions.Shell;

// Default settings of this client module: read by the WebApi's client-modules core module when the file is uploaded.
// Open to every signed-in user: what each one may do is decided by the API (social.* permissions in the user's tenant),
// and the pages show its answer. The API is tenant-bound, so sign in to a tenant to use it.
[assembly: ClientModule(Name = "Social", Layout = "default", RoutePrefixes = new[] { "social" },
    Dependencies = new[] { "WebApi.Modules.Social.Client" }, Styles = new[] { "social.css" },
    NavTitle = "Social", NavHref = "social/queue", NavOrder = 70)]

// The menu (it replaces the NavTitle entry): one group with a link per page. Each link shows for those who may use its page.
[assembly: MenuGroup("social", "Social", Icon = "share-2", Order = 70)]
[assembly: MenuLink("queue", "Posts", "social/queue", Parent = "social", Icon = "list", Order = 10,
    Permissions = new[] { "social.publish", "social.analytics.read" })]
[assembly: MenuLink("post-now", "Post now", "social/post-now", Parent = "social", Icon = "send", Order = 20,
    Permissions = new[] { "social.publish" })]
[assembly: MenuLink("videos", "YouTube videos", "social/videos", Parent = "social", Icon = "video", Order = 22,
    Permissions = new[] { "social.publish", "social.analytics.read" })]
[assembly: MenuLink("stats", "Numbers and comments", "social/stats", Parent = "social", Icon = "bar-chart", Order = 24,
    Permissions = new[] { "social.stats.read", "social.comments.read" })]
[assembly: MenuLink("rules", "Posting rules", "social/rules", Parent = "social", Icon = "filter", Order = 25,
    Permissions = new[] { "social.rules.manage" })]
[assembly: MenuLink("accounts", "Accounts", "social/accounts", Parent = "social", Icon = "link", Order = 30,
    Permissions = new[] { "social.accounts.manage", "social.settings.read" })]
[assembly: MenuLink("settings", "Settings", "social/settings", Parent = "social", Icon = "settings", Order = 40,
    Permissions = new[] { "social.settings.read", "social.settings.manage" })]
