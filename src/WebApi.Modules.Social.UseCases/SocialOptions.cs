namespace soft.square.net.WebApi.Modules.Social.UseCases;

/// <summary>
/// Module settings (section <c>Social</c>; defaults in the manifest, changed on the Host Modules page). The Facebook app
/// id and secret belong to the platform, not to a tenant: set them in the host's settings
/// (<c>Modules:Settings:social:Social:Facebook:AppSecret</c>), never in this repository.
/// </summary>
public sealed class SocialOptions
{
    /// <summary>The largest page a list returns.</summary>
    public int MaxPageSize { get; set; } = 100;

    /// <summary>The gateway (this platform's API origin), where Content's public API is read as the caller.</summary>
    public string ApiBaseUrl { get; set; } = "http://localhost:5080";

    /// <summary>
    /// The public address of the tenant's site, which the story's path is added to (<c>https://news.example.com</c>).
    /// S1 keeps one per module; the tenant's own host list (Seo's site settings) replaces it later.
    /// </summary>
    public string SiteBaseUrl { get; set; } = "";

    public TelegramOptions Telegram { get; set; } = new();
    public FacebookOptions Facebook { get; set; } = new();
    public ApprovalOptions Approval { get; set; } = new();
    public UtmOptions Utm { get; set; } = new();
    public SchedulerOptions Scheduler { get; set; } = new();
    public LegalEntityOptions LegalEntity { get; set; } = new();
}

public sealed class TelegramOptions
{
    /// <summary>The Bot API's address; the bot token goes into the path of each call.</summary>
    public string ApiBaseUrl { get; set; } = "https://api.telegram.org";
}

public sealed class FacebookOptions
{
    /// <summary>The platform's Meta app. Empty: Facebook cannot be connected in this deployment.</summary>
    public string AppId { get; set; } = "";
    /// <summary>The app secret. Write-only: read by the OAuth code exchange, never returned or logged.</summary>
    public string AppSecret { get; set; } = "";
    /// <summary>
    /// Where Facebook sends the browser after the sign-in: a page of the Blazor client (<c>https://host/social/oauth/facebook</c>),
    /// which hands the code and state to the API as the signed-in user. Must be listed in the Meta app.
    /// </summary>
    public string RedirectUri { get; set; } = "";
    public string GraphBaseUrl { get; set; } = "https://graph.facebook.com";
    public string DialogBaseUrl { get; set; } = "https://www.facebook.com";
    /// <summary>The Graph API version, in one place. Check it against Meta's changelog before each release.</summary>
    public string ApiVersion { get; set; } = "v23.0";
    public string Scopes { get; set; } = "pages_show_list,pages_read_engagement,pages_manage_posts";
    /// <summary><c>link</c>: a link post (the image comes from the page's Open Graph tags); <c>photo</c>: the lead image as a photo post with the link in its caption.</summary>
    public string PostMode { get; set; } = "link";

    public bool Configured => AppId.Length > 0 && AppSecret.Length > 0 && RedirectUri.Length > 0;
}

public sealed class ApprovalOptions
{
    /// <summary>The id of the Elsa workflow definition that asks the approvers (author it in Elsa Studio; see the README).</summary>
    public string Definition { get; set; } = "social-post-approval";
}

public sealed class UtmOptions
{
    /// <summary>Add utm_source (the network), utm_medium and utm_campaign to the link a post carries.</summary>
    public bool Enabled { get; set; } = true;
    public string Medium { get; set; } = "social";
    public string Campaign { get; set; } = "newsroom";
}

public sealed class SchedulerOptions
{
    /// <summary>Whether this replica runs the scheduler (scheduled posts and their retries).</summary>
    public bool Enabled { get; set; } = true;
    public int PollSeconds { get; set; } = 30;
    /// <summary>How long a replica holds a post it picked; a crashed replica's hold runs out after this.</summary>
    public int LeaseSeconds { get; set; } = 120;
    public int BatchSize { get; set; } = 10;
    /// <summary>Tries of a scheduled post (the first included) before it is left as failed.</summary>
    public int MaxAttempts { get; set; } = 3;
    /// <summary>Wait before the next try, times the attempt number.</summary>
    public int RetryMinutes { get; set; } = 5;
}

public sealed class LegalEntityOptions
{
    /// <summary><c>organization</c> (default): the tenant's legal entity from Module.Organization. <c>stub</c>: a fixed answer for development without Organization (see <see cref="StubComplete"/>).</summary>
    public string Source { get; set; } = "organization";

    /// <summary>
    /// The stub reader's answer while Organization's legal-entity contract is not here yet: true means "complete". Set false to
    /// see the Connect buttons gated.
    /// </summary>
    public bool StubComplete { get; set; } = true;
}
