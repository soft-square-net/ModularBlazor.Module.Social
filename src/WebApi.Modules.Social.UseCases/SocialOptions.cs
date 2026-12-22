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
    public YouTubeOptions YouTube { get; set; } = new();
    public StatsOptions Stats { get; set; } = new();
    /// <summary>How long a call waits for another call on the same X account (X rotates the token on each use, so they cannot overlap) before it is told to try later.</summary>
    public int AccountLockWaitSeconds { get; set; } = 30;
    public XOptions X { get; set; } = new();
    public LinkedInOptions LinkedIn { get; set; } = new();
    public TikTokOptions TikTok { get; set; } = new();
    public OwnAppOptions OwnApps { get; set; } = new();
    public InstagramOptions Instagram { get; set; } = new();
    public ApprovalOptions Approval { get; set; } = new();
    public UtmOptions Utm { get; set; } = new();
    public SchedulerOptions Scheduler { get; set; } = new();
    public LegalEntityOptions LegalEntity { get; set; } = new();
    public LegalPagesOptions Legal { get; set; } = new();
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

/// <summary>X (Twitter). The API is pay-per-use, so posting is <b>off until a monthly spend cap is set</b>.</summary>
public sealed class XOptions
{
    /// <summary>The platform's X OAuth 2.0 client. Empty: X cannot be connected in this deployment.</summary>
    public string ClientId { get; set; } = "";
    /// <summary>The client secret (confidential client). Write-only: read by the code exchange and the refresh, never returned or logged.</summary>
    public string ClientSecret { get; set; } = "";
    public string RedirectUri { get; set; } = "";
    public string AuthorizeUrl { get; set; } = "https://x.com/i/oauth2/authorize";
    public string TokenUrl { get; set; } = "https://api.x.com/2/oauth2/token";
    /// <summary>Where a token is revoked when its account is disconnected (documented endpoint; unverified against the live service).</summary>
    public string RevokeUrl { get; set; } = "https://api.x.com/2/oauth2/revoke";
    public string ApiBaseUrl { get; set; } = "https://api.x.com/2";
    /// <summary><c>offline.access</c> gives the refresh token the module keeps. Unverified: check the scope names on X's pages.</summary>
    public string Scopes { get; set; } = "tweet.read tweet.write users.read offline.access media.write";
    /// <summary>
    /// The most this tenant may spend on X in a calendar month, in US dollars. <b>0 (the default) means posting and reading are blocked</b>, not unlimited:
    /// the cap is counted against the estimated costs below (the module's own estimate, not X's bill).
    /// </summary>
    public decimal MonthlySpendCapUsd { get; set; }
    /// <summary>The estimated cost of one post, shown in the UI and counted against the cap. A placeholder: set it from X's current price list.</summary>
    public decimal CostPerPostUsd { get; set; } = 0.01m;
    /// <summary>The estimated cost of one read of a post's numbers (the poller counts it against the cap too).</summary>
    public decimal CostPerReadUsd { get; set; } = 0.005m;
    /// <summary>
    /// Attach the story's lead image to the post as media. Off by default: the link in the post already shows the image as a card (from the page's Open Graph
    /// tags), and a media upload is another paid call.
    /// </summary>
    public bool AttachImage { get; set; }
    public int MaxImageMegabytes { get; set; } = 5;
    public bool Configured => ClientId.Length > 0 && ClientSecret.Length > 0 && RedirectUri.Length > 0;
    public long MonthlyCapMicro => (long)(MonthlySpendCapUsd * 1_000_000m);
    public long PostCostMicro => (long)(CostPerPostUsd * 1_000_000m);
    public long ReadCostMicro => (long)(CostPerReadUsd * 1_000_000m);
}

/// <summary>Bring your own app: whether a tenant may register its own OAuth app for a network instead of using the platform's.</summary>
public sealed class OwnAppOptions
{
    /// <summary>On by default. Off: the routes refuse and every account uses the platform's apps.</summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>LinkedIn: a post with a link to an organization Page the connected member administers (Community Management API; every address and name here is unverified).</summary>
public sealed class LinkedInOptions
{
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    /// <summary>The page of the Blazor client (<c>https://host/social/oauth/linkedin</c>) that hands the code to the API; listed in the LinkedIn app.</summary>
    public string RedirectUri { get; set; } = "";
    public string AuthorizeUrl { get; set; } = "https://www.linkedin.com/oauth/v2/authorization";
    public string TokenUrl { get; set; } = "https://www.linkedin.com/oauth/v2/accessToken";
    /// <summary>Where a token is revoked when its account is disconnected (documented endpoint; unverified against the live service).</summary>
    public string RevokeUrl { get; set; } = "https://www.linkedin.com/oauth/v2/revoke";
    public string ApiBaseUrl { get; set; } = "https://api.linkedin.com/rest";
    /// <summary>The <c>LinkedIn-Version</c> header (yyyymm); LinkedIn retires versions after about a year.</summary>
    public string ApiVersion { get; set; } = "202511";
    /// <summary>Unverified: posting for and reading an organization needs these and an approved Community Management API product.</summary>
    public string Scopes { get; set; } = "w_organization_social r_organization_social rw_organization_admin";
    /// <summary>
    /// Whether LinkedIn has approved the app's Community Management API access beyond the development tier. <b>false</b> (default): the UI says so up front
    /// (the development tier is for testing: few members, low limits, no refresh tokens for most apps).
    /// </summary>
    public bool CommunityManagementApproved { get; set; }
    public bool Configured => ClientId.Length > 0 && ClientSecret.Length > 0 && RedirectUri.Length > 0;
}

/// <summary>TikTok videos through the Content Posting API (every address and name here is unverified).</summary>
public sealed class TikTokOptions
{
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    /// <summary>The page of the Blazor client (<c>https://host/social/oauth/tiktok</c>); listed in the TikTok app.</summary>
    public string RedirectUri { get; set; } = "";
    public string AuthorizeUrl { get; set; } = "https://www.tiktok.com/v2/auth/authorize/";
    public string TokenUrl { get; set; } = "https://open.tiktokapis.com/v2/oauth/token/";
    /// <summary>Where a token is revoked when its account is disconnected (documented endpoint; unverified against the live service).</summary>
    public string RevokeUrl { get; set; } = "https://open.tiktokapis.com/v2/oauth/revoke/";
    public string ApiBaseUrl { get; set; } = "https://open.tiktokapis.com/v2";
    public string Scopes { get; set; } = "user.info.basic,video.publish";
    /// <summary>
    /// Whether TikTok has audited the app's Content Posting API client. <b>false</b> (default): TikTok forces every post of an unaudited client to
    /// private (only the account holder sees it), whatever is asked, and the UI says so before anyone uploads.
    /// </summary>
    public bool Audited { get; set; }
    public string DefaultPrivacy { get; set; } = "private";
    public bool RequiresApproval { get; set; } = true;
    public bool AuthorMayApprove { get; set; }
    /// <summary>One upload chunk in MiB (unverified: TikTok takes chunks of 5 to 64 MiB, the last up to 128).</summary>
    public int ChunkMegabytes { get; set; } = 10;
    public int MaxVideoMegabytes { get; set; } = 1024;
    /// <summary>Waits and looks at the publish status after the upload.</summary>
    public int StatusPollSeconds { get; set; } = 5;
    public int StatusPollAttempts { get; set; } = 24;
    /// <summary>A caption's limit in characters (unverified).</summary>
    public int CaptionLimit { get; set; } = 2200;
    public bool Configured => ClientId.Length > 0 && ClientSecret.Length > 0 && RedirectUri.Length > 0;
}

/// <summary>Instagram (professional accounts) through the Meta business login, with the same Meta app as Facebook.</summary>
public sealed class InstagramOptions
{
    /// <summary>The page of the Blazor client (<c>https://host/social/oauth/instagram</c>) that hands the code to the API; listed in the Meta app.</summary>
    public string RedirectUri { get; set; } = "";
    /// <summary>Unverified: the permissions Instagram publishing and reading asked through Facebook Login; each needs App Review.</summary>
    public string Scopes { get; set; } = "instagram_basic,instagram_content_publish,instagram_manage_comments,instagram_manage_insights,pages_show_list,pages_read_engagement,business_management";
    /// <summary>
    /// Whether Meta has approved the app's Instagram permissions (App Review) and the business verified. While <c>false</c> (the default) only people with a role on
    /// the Meta app (admins, developers, testers) can connect and post, and the UI says so up front.
    /// </summary>
    public bool AppReviewed { get; set; }
    /// <summary>Hosts the image may be at (it must be a public https address Meta can fetch); empty: the hosts of the site and the API.</summary>
    public string ImageHosts { get; set; } = "";
    /// <summary>The wait between two looks at the media container's status, and how many looks (about a minute in all by default).</summary>
    public int StatusPollSeconds { get; set; } = 3;
    public int StatusPollAttempts { get; set; } = 20;
    public bool Configured(FacebookOptions facebook) => facebook.Configured && RedirectUri.Length > 0;
}

public sealed class YouTubeOptions
{
    /// <summary>The platform's Google OAuth client (an API project's). Empty: YouTube cannot be connected in this deployment.</summary>
    public string ClientId { get; set; } = "";
    /// <summary>The client secret. Write-only: read by the code exchange and the token refresh, never returned or logged.</summary>
    public string ClientSecret { get; set; } = "";
    /// <summary>A page of the Blazor client (<c>https://host/social/oauth/youtube</c>) that hands the code and state to the API. Must be listed in the Google client.</summary>
    public string RedirectUri { get; set; } = "";
    public string AuthorizeUrl { get; set; } = "https://accounts.google.com/o/oauth2/v2/auth";
    public string TokenUrl { get; set; } = "https://oauth2.googleapis.com/token";
    /// <summary>Where a token is revoked when its account is disconnected (documented endpoint; unverified against the live service).</summary>
    public string RevokeUrl { get; set; } = "https://oauth2.googleapis.com/revoke";
    public string ApiBaseUrl { get; set; } = "https://www.googleapis.com/youtube/v3";
    public string UploadUrl { get; set; } = "https://www.googleapis.com/upload/youtube/v3/videos";
    /// <summary>The permissions asked: upload, read the channel, and delete a video again. Check them on Google's pages.</summary>
    public string Scopes { get; set; } = "https://www.googleapis.com/auth/youtube.upload https://www.googleapis.com/auth/youtube.readonly https://www.googleapis.com/auth/youtube.force-ssl";

    /// <summary>
    /// Whether the platform's API project has passed YouTube's API compliance audit. <b>false</b> (the default): videos uploaded by an
    /// unaudited project are locked to private by YouTube whatever privacy is asked for, so the pages say so before anyone uploads.
    /// Set it to true only after Google confirmed the audit.
    /// </summary>
    public bool ApiProjectAudited { get; set; }
    /// <summary>The privacy a new video draft starts with: <c>private</c> (the safe default), <c>unlisted</c> or <c>public</c>.</summary>
    public string DefaultPrivacy { get; set; } = "private";
    /// <summary>YouTube's category id of a new video (25: News and Politics).</summary>
    public string CategoryId { get; set; } = "25";
    /// <summary>Every video goes through approval (see the approval workflow); a unit is needed to find the approvers.</summary>
    public bool RequiresApproval { get; set; } = true;
    public bool AuthorMayApprove { get; set; }
    /// <summary>The size of one upload chunk, in MiB (YouTube wants a multiple of 256 KiB; 8 MiB is a multiple).</summary>
    public int ChunkMegabytes { get; set; } = 8;
    public int MaxVideoMegabytes { get; set; } = 4096;
    /// <summary>The host of the embed address: the privacy-enhanced player by default.</summary>
    public string EmbedHost { get; set; } = "www.youtube-nocookie.com";
    /// <summary>
    /// The hosts a video file may be read from (comma separated). Empty: only the hosts of <c>SiteBaseUrl</c> and <c>ApiBaseUrl</c>.
    /// The module reads the file itself, so this keeps it from fetching an address someone typed in.
    /// </summary>
    public string SourceHosts { get; set; } = "";

    public bool Configured => ClientId.Length > 0 && ClientSecret.Length > 0 && RedirectUri.Length > 0;
}

/// <summary>The read-back of numbers and comments (S5): how often, how much, and for how long.</summary>
public sealed class StatsOptions
{
    /// <summary>Whether this replica runs the stats poller.</summary>
    public bool Enabled { get; set; } = true;
    public int PollSeconds { get; set; } = 60;
    public int LeaseSeconds { get; set; } = 300;
    public int BatchSize { get; set; } = 10;
    /// <summary>A post older than this is not polled any more (its numbers stay as last read).</summary>
    public int MaxAgeDays { get; set; } = 90;
    /// <summary>Minutes between two reads of a post, by its age: under a day, under a week, under 30 days, older.</summary>
    public int FreshMinutes { get; set; } = 15;
    public int WeekMinutes { get; set; } = 180;
    public int MonthMinutes { get; set; } = 1440;
    public int OldMinutes { get; set; } = 10080;
    /// <summary>After a failed read the wait is this many minutes times 2 to the power of the failures, up to the maximum.</summary>
    public int BackoffBaseMinutes { get; set; } = 10;
    public int BackoffMaxMinutes { get; set; } = 360;

    public bool ReadComments { get; set; } = true;
    public int CommentPageSize { get; set; } = 50;
    /// <summary>Pages of comments one read of a post may fetch (newest first; it stops at the first page that holds nothing new).</summary>
    public int MaxCommentPagesPerRun { get; set; } = 2;
    /// <summary>Comments older than this many days (by when they were written) are deleted. 0: kept until the post's takedown.</summary>
    public int CommentRetentionDays { get; set; } = 180;
    /// <summary>When a story is unpublished, delete the comments read for its posts (the numbers stay).</summary>
    public bool PurgeCommentsOnUnpublish { get; set; } = true;

    /// <summary>Announce each fresh read as the integration event <c>social.metrics-snapshot.v1</c> (totals only, no personal data).</summary>
    public bool PublishSnapshots { get; set; }

    /// <summary>
    /// The most quota units the poller may spend on YouTube in one quota day for this tenant. The Data API's project quota is shared by
    /// every tenant and by uploads (1,600 units each), so this is a ceiling for the reads, not a guarantee. Unverified costs: see the README.
    /// </summary>
    public int YouTubeDailyUnits { get; set; } = 300;
    public int YouTubeStatsCost { get; set; } = 1;
    public int YouTubeCommentsCost { get; set; } = 1;
    /// <summary>The most Graph calls the poller may make for Facebook in one day, for this tenant.</summary>
    public int FacebookDailyCalls { get; set; } = 2000;
    /// <summary>Instagram reads go through the same Graph API; counted apart from Facebook's.</summary>
    public int InstagramDailyCalls { get; set; } = 2000;
    /// <summary>YouTube's quota resets at midnight Pacific time; this shifts UTC to approximate it (-8 is Pacific standard time).</summary>
    public int QuotaDayOffsetHours { get; set; } = -8;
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

/// <summary>The public legal pages (privacy, terms, data deletion) and the removal that Meta's data-deletion callback queues.</summary>
public sealed class LegalPagesOptions
{
    /// <summary>
    /// The origin the pages' addresses are built on (<c>https://news.example.com</c>, no path). Empty: <c>https://</c> and the organisation's
    /// primary domain from Organization; if that is not known either, the address the request came to.
    /// </summary>
    public string BaseUrl { get; set; } = "";

    /// <summary>Whether this replica carries out the queued removals.</summary>
    public bool ProcessorEnabled { get; set; } = true;
    public int ProcessorSeconds { get; set; } = 30;
    public int ProcessorBatch { get; set; } = 20;

    /// <summary>How far a TikTok webhook's timestamp may be from now (a replay guard; TikTok documents no value).</summary>
    public int WebhookToleranceSeconds { get; set; } = 300;
}
