# Social: providers, flows and security

## One interface per network

`ISocialNetwork` (UseCases/Networks) is the only thing the use cases know about a network:

| Member | Meaning |
| --- | --- |
| `Key` | `telegram` or `facebook` |
| `Limit(withImage)` / `Measure(text, link)` | the network's limit and how it counts a post (by code point, never `string.Length`) |
| `ConnectAsync` | checks the credential and target, returns the account the network knows |
| `PublishAsync` | one post; returns the network's id and link |
| `DeleteAsync` | takes a post down |

A provider holds no state and no secret. The use case reveals the token from the vault for the one call and hands it in.
A provider never throws for an HTTP error: it returns a `NetworkError` of kind `Token` (reconnect), `Rejected` (this
request will fail again), `RateLimited` (with retry-after) or `Unavailable` (try again). Messages hold no token, address
or response body.

### Telegram (Bot API)

Credentials: bot token (from BotFather) and the channel (`@name` or `-100…` id). Connect calls `getMe`, `getChat` and
`getChatMember` and requires the bot to be an administrator that may post. A post is `sendPhoto` (caption up to 1024) or
`sendMessage` (up to 4096) in HTML mode: the text is escaped, the link is one anchor on its own line (so an Arabic text and
a left-to-right address never mix). If Telegram cannot use the photo the post goes out as a message. The token is in the
request path, so the HttpClient's own logging is removed and errors are redacted.

### Facebook Page (Graph API)

Credentials: a Page access token obtained by the OAuth flow below. A post is `POST /{page}/feed` with `message` and `link`
(the card's image comes from the story's Open Graph tags, which Seo checks) or, with `PostMode=photo`, `POST /{page}/photos`
with the lead image and the text and link as caption. The token goes in the `Authorization: Bearer` header, never in an
address. Base addresses and the Graph version are settings.

**OAuth flow** (the browser redirect carries no bearer token, so the callback is a page of the Blazor client):

1. `POST /accounts/facebook/start`: the server stores a state and a PKCE verifier (the verifier in the vault) and returns the
   Facebook dialog address (state, S256 challenge, scopes). Gated by the legal-entity check.
2. The user signs in at Facebook and chooses permissions; Facebook redirects to `/social/oauth/facebook` (the client page).
3. The page posts `code` and `state` to `POST /accounts/facebook/complete` as the signed-in user. The server checks the state
   belongs to that user and is fresh (15 minutes), exchanges the code with the verifier (the app secret in a POST body),
   swaps it for a long-lived token and lists the user's Pages. One Page is connected at once; several are returned for
   `POST /accounts/facebook/page`. The user token and the verifier are forgotten afterwards.

## Post now

`GET /teaser` reads the story through Content's public API (`/api/content/public/{id}?culture=`), builds the text from the
title (right-to-left safe: a mixed-direction title is wrapped in directional isolates, stray bidi overrides are removed) and
returns the absolute link, the lead image and each network's count against its limit. The editor may change the text.
`POST /posts` reads the story again (link and image are never taken from the caller), checks the account and the poster
list, and sends.

**Idempotency.** The key is `storyId|revision|network|accountId` with a unique index per tenant. The same story version to
the same account: the first post is returned (`alreadySent`) and nothing is sent; a `Failed` post is retried on the same row
(`attempts` counts); one that is `Posting` is a conflict. A new live version of the story is a new post.

## Rules, drafts, events and the scheduler

See the README ("Rules, drafts and the scheduler (S2)") for the behaviour. In short: Content's `post-published` makes a
**draft** per matching rule, `post-updated` flags unsent drafts, `post-unpublished` flags every post and deletes none; a person
sends, edits, schedules or cancels a draft; the hosted `SocialScheduler` sends due scheduled posts under a per-post lease
(owner, expiry, `Version` as the concurrency token) and retries transient failures. All sending goes through one class,
`PostSender`, shared by Post now, Send and the scheduler: it reveals the token for the one call, stores the result, audits.
UTM tags (`utm_source` = network, `utm_medium`, `utm_campaign` from settings) are added when the post is made, so what is
stored and audited is the link that was sent. S3 will add an approval step (Elsa) and the choice to post without a click.

## Approval

See the README ("Approval (S3)"). A rule can require approval (default on): the draft is saved `PendingApproval` together
with a `social.workflow-signal.v1` outbox row; the engine confirms it on `workflow/posts/{id}/confirm-submitted`, asks the
module for the approvers (`unit:{unitId}` minus the submitter), and sends `approve` / `reject` as the `social` domain identity.
Every call passes the platform's `WorkflowEventGuard`, `WorkflowApproversGuard` or `WorkflowCommandGuard` first; the module adds the
post's state and version, the author rule and idempotency by command id (saved with the post in one transaction). The only
sendable posts are those without an approval requirement or with `ApprovedAt` set; an edit of the text clears it.

## YouTube

`YouTubeNetwork` implements `ISocialNetwork` for a channel; the post is a **video**, so `PublishRequest` carries an optional
`VideoPublish` (file address, title, tags, privacy, made-for-kids, category, language, and the callbacks of a resumable upload:
session started, progress, session lost). The provider opens the file through `IVideoSource` (`HttpVideoSource`: allowed hosts only,
ranges, no redirects, a size cap) and gives the upload to `IYouTubeClient` (`YouTubeClient`: refresh token to access token per call,
resumable protocol). The video's own data is `PostVideo` (table `post_videos`, key = the post's id); the post holds the description
as its text and the story link, and its state (draft, approval, schedule) is the same as any post's. `PostSender` loads the video,
passes the callbacks (the session address goes to the vault, the progress to the row), and after a successful upload saves the
video id on the post, announces `social.video-published.v1` and, if YouTube kept the video private although a wider privacy was
asked for, audits `video.private-until-audit` (the UI shows the audit limit in advance through `YouTubeApiAudited`). Embeds are read
with `GET /videos/embeds?storyId=` or the event. See the README ("YouTube (S4)") for settings, flows and what is not verified.

## Numbers and comments

`ISocialNetwork` has optional read-back members (`SupportsStats`, `SupportsComments`, `ReadStatsAsync`, `ReadCommentsAsync`; default: not
supported). The `MetricsPoller` hosted service calls `MetricsRunner` per tenant: it claims a `SocialMetric` row under a lease, checks the network's
daily budget (`UsageBudget`, rows in `api_usage`), reveals the token for the one call, stores the numbers and (read only) the new comments, and
schedules the next read by the post's age or backs off after a failure. Comments keep only the display name the network gives, are cleaned of
bidirectional overrides, and are deleted by retention, on unpublish, on takedown and on request. See the README ("Numbers and comments (S5)") for
the settings, the quota handling, the optional `social.metrics-snapshot.v1` event and what is not verified.

## X and Instagram

`XNetwork` hands the post to `IXClient` (OAuth 2.0 refresh token; X rotates it per use, so the client reports the new one through the scoped `CredentialRotation` and `AccountCredentials` saves it after every call,
including failed ones and the connect call). X's length rules are only in `XTextCounter`. X is pay per use: `UsageBudget` counts the estimated cost in micro-dollars per calendar month against
`Social:X:MonthlySpendCapUsd` (0 blocks), in `PostSender` before the call (refunded when the call did not reach X) and in the poller before each read. `InstagramNetwork` publishes an image (public https
address on an allowed host) through `IInstagramClient`: create the media container, poll `status_code`, publish. Calls on an X account run one at a time under a database lease (`IAccountLeases`), and the cap is counted atomically (`IUsageCounter`). Rules skip an Instagram story with no usable image (audit `rule.skipped`). Both implement the S5 read-back (X: numbers only; Instagram: numbers and comments). Instagram's
App Review state is the setting `Social:Instagram:AppReviewed`, shown on the Accounts page. See the README ("X and Instagram (S6)") for the settings and what is not verified.

## LinkedIn, TikTok and bring your own app

`LinkedInNetwork` posts text and the story link (an article card) to a Page the connected member administers (`ILinkedInClient`; the refresh token is exchanged for an access token per call). `TikTokNetwork` posts a video through `ITikTokClient` (init, chunked upload, status polling); an app TikTok has not audited can only post private, which the video shows like YouTube's private-until-audit case. TikTok rotates its refresh token, so its calls take the account lease. Neither network supports numbers or comments here.

Bring your own app: a tenant registers its own client id and secret (`TenantApp`, the secret in the vault) for YouTube, X, LinkedIn or TikTok. `AppSelection` (scoped) says which app the current call uses: it is set from `SocialAccount.OwnApp` before every provider call and from the sign-in state while connecting, and `IAppCredentials` resolves the platform's or the tenant's app. The platform's signer/platform-apps mailbox gate does **not** apply to a tenant's own app; the tenant answers for that app's review and the network's terms. See the README (S7) for settings, routes and what is unverified.

## Secrets

- Tokens are stored through the platform's `ISecretVault`; the database holds only the opaque reference, and no API ever
  returns a token or a reference (`hasToken` only).
- The Meta app id and secret are platform settings (placeholders in the manifest, set them in the host).
- Failure messages, logs and audit details are cleaned with `Redact.Secrets`; the tests assert that no token reaches a log,
  an error, a DTO or a table.
- `social.accounts.manage` is blocked while acting as another user.

## Legal-entity gate

Connect (and the Facebook sign-in) need the tenant's legal entity to be complete. `OrganizationLegalEntityStatusReader` reads
Organization's `LegalEntityDto` through `HttpLegalEntityReader` and maps `LegalEntityCompleteness.Missing` (page URLs not
required) and `PrimaryDomain` onto Social's `LegalEntityStatus`; see the README for the details (including the signer: required for Facebook through `MissingForPlatformApps`, not for Telegram), the temporary project
reference and the signer (Facebook needs it, via `MissingForPlatformApps`; Telegram does not). `Social:LegalEntity:Source=stub` is for development without Organization.

## Platform apps settings

`GET/PUT /settings`: the contact mailbox for the Meta and Google reviews (module-owned, validated, audited, read-only with
`social.settings.read`, changed with `social.settings.manage`). Without it `POST /accounts/facebook/start` answers Conflict.
The legal-entity data (including `PrimaryDomain`) stays in Organization.

## Legal pages and data deletion

Public privacy, terms and data-deletion pages (Arabic default, English on request) and Meta's data-deletion callback are served anonymously under
`/api/social/legal/...`; see the README section "Legal pages and data deletion (S8)" for the URLs, the snapshot of the organisation's public details,
the removal flow and what is unverified or not built.
Meta's deauthorize callback (`POST /api/social/legal/meta/deauthorize`) disconnects the person's platform-app accounts in every tenant and forgets their tokens, keeping comments and numbers.
Disconnecting an account revokes its token at X, LinkedIn, TikTok and Google/YouTube (best effort: the disconnect is saved first, a failed revoke is queued in
`pending_revocations` and retried by the background service, and the token is deleted locally after six failed tries). Telegram has no revoke call (BotFather, manual).
TikTok sends `authorization.removed` to `POST /api/social/legal/tiktok/webhook` (signed with the app's client secret): the person's accounts are disconnected, and
when the TikTok account was deleted the comments and numbers go too. X, LinkedIn and Google send nothing when a person removes the app. See the README for the table.

The Settings page lists the five addresses to paste into the Meta app registration (`SettingsDto.LegalUrls`), once the details are complete.

## Typed reject reason

After an approver chooses *reject*, a second question asks for a `reason` (approving asks for none); the engine passes it to `social.reject` as `input.reason`, and the post keeps it (trimmed, at most
1,000 characters, the old fixed text when nothing usable). See the README, "The typed reason".

## Audit

Every connect, disconnect, poster change, post, failure and take-down writes an `AuditEntry` (who, who acted, account,
post, detail). Each write is its own save (not atomic with the main change).
