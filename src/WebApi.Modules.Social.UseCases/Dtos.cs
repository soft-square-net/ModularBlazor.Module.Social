using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases;

/// <summary>
/// An account as the API shows it. There is no token and no reference to one: <see cref="HasToken"/> says one is stored.
/// </summary>
public sealed record AccountDto(Guid Id, string Network, string ExternalId, string DisplayName, string Status, bool HasToken,
    IReadOnlyList<string> PosterIds, string ConnectedBy, DateTimeOffset ConnectedAt, string? LastError, bool OwnApp = false)
{
    public static AccountDto From(SocialAccount a) =>
        new(a.Id, a.Network, a.ExternalId, a.DisplayName, a.Status.ToString(), a.HasSecret, a.Posters, a.ConnectedBy, a.ConnectedAt, a.LastError, a.OwnApp);
}

public sealed record PostDto(Guid Id, string StoryId, string Revision, string Culture, string Network, Guid AccountId, string? AccountName,
    string State, string Text, string LinkUrl, string? ImageUrl, string? ExternalId, string? ExternalUrl, string? Error, int Attempts,
    string CreatedBy, string? ActedBy, DateTimeOffset CreatedAt, DateTimeOffset? PostedAt, bool AlreadySent = false,
    string Source = "manual", Guid? RuleId = null, DateTimeOffset? DueAt = null, DateTimeOffset? UnpublishedAt = null, DateTimeOffset? StoryChangedAt = null,
    bool RequiresApproval = false, string? SubmittedBy = null, string? ApprovedBy = null, DateTimeOffset? ApprovedAt = null, string? RejectionReason = null,
    string? RejectedBy = null)
{
    public static PostDto From(SocialPost p, string? accountName = null, bool alreadySent = false) =>
        new(p.Id, p.StoryId, p.Revision, p.Culture, p.Network, p.AccountId, accountName, p.State.ToString(), p.Text, p.LinkUrl, p.ImageUrl,
            p.ExternalId, p.ExternalUrl, p.Error, p.Attempts, p.CreatedBy, p.ActedBy, p.CreatedAt, p.PostedAt, alreadySent, p.Source, p.RuleId, p.DueAt, p.UnpublishedAt, p.StoryChangedAt,
            p.RequiresApproval, p.SubmittedBy, p.ApprovedBy, p.ApprovedAt, p.RejectionReason, p.RejectedBy);
}

public sealed record PostPage(IReadOnlyList<PostDto> Items, int Page, int PageSize, int Total);

/// <summary>
/// What a network allows for the teaser: its limit, how the network counts the original text (not string.Length), and what
/// the post adds to the text it is counted with (Telegram counts the link too): count an edited text as its code points plus <see cref="Overhead"/>.
/// </summary>
/// <param name="EstimatedCostUsd">What one post to this network is estimated to cost (X only: it is pay-per-use); null for the free ones.</param>
public sealed record NetworkLimit(string Network, int Limit, int Used, int Overhead, decimal? EstimatedCostUsd = null);

public sealed record TeaserDto(string StoryId, string Culture, IReadOnlyList<string> Languages, string Title, string Text, string LinkUrl,
    string? ImageUrl, string Revision, IReadOnlyList<NetworkLimit> Limits);

public sealed record LegalEntityDto(bool IsComplete, IReadOnlyList<string> MissingFields, string? LegalNameAr, string? LegalNameEn,
    string? ContactMailbox, string? PrivacyPolicyUrl, string? TermsUrl, string? DataDeletionUrl, string? PrimaryDomain,
    bool PlatformAppsComplete, IReadOnlyList<string> MissingForPlatformApps, SignerDto? Signer)
{
    public static LegalEntityDto From(LegalEntityStatus s) =>
        new(s.IsComplete, s.MissingFields, s.LegalNameAr, s.LegalNameEn, s.ContactMailbox, s.PrivacyPolicyUrl, s.TermsUrl, s.DataDeletionUrl, s.PrimaryDomain,
            s.PlatformAppsComplete, s.MissingForPlatformApps,
            s.Signer is { } g ? new SignerDto(g.DisplayName, g.PositionTitleEn, g.PositionTitleAr, g.UnitNameEn, g.UnitNameAr, g.UnitRule) : null);
}

/// <summary>The signer of the platform apps, from Organization (read-only; no person id).</summary>
public sealed record SignerDto(string DisplayName, string? PositionTitleEn, string? PositionTitleAr, string UnitNameEn, string UnitNameAr, string UnitRule);

/// <summary>What the Accounts page needs: whether Connect may be used, and which networks this platform offers.</summary>
public sealed record ReadinessDto(LegalEntityDto LegalEntity, bool CanConnect, bool TelegramAvailable, bool FacebookAvailable, string? SiteBaseUrl, bool ContactMailboxSet, bool CanConnectFacebook,
    bool YouTubeAvailable = false, bool YouTubeApiAudited = false, bool XAvailable = false, decimal XCostPerPostUsd = 0, decimal XMonthlyCapUsd = 0, decimal XSpentUsd = 0,
    bool InstagramAvailable = false, bool InstagramAppReviewed = false,
    bool LinkedInAvailable = false, bool LinkedInCommunityManagementApproved = false, bool TikTokAvailable = false, bool TikTokAudited = false, bool OwnAppsAllowed = false);

/// <summary>The Settings page: the platform apps' contact mailbox (editable with social.settings.manage), and what Organization says (read-only). <c>LegalUrls</c> are the addresses of the public legal pages, null until the organisation's details, primary domain and the mailbox are all there.</summary>
public sealed record SettingsDto(string? ContactMailbox, DateTimeOffset? UpdatedAt, string? UpdatedBy, bool PlatformAppsReady, string? PrimaryDomain, LegalEntityDto LegalEntity, Legal.LegalUrlsDto? LegalUrls = null);

public sealed record FacebookStartDto(string AuthorizeUrl, string State);
public sealed record FacebookPageDto(string Id, string Name);
/// <summary>After the code exchange: the account when there was one Page, else the Pages to choose from (no tokens in it).</summary>
public sealed record FacebookCompleteDto(string State, AccountDto? Connected, IReadOnlyList<FacebookPageDto> Pages);

/// <summary>A rule: which stories (language, section, category) become drafts for which account.</summary>
public sealed record RuleDto(Guid Id, string Name, bool Enabled, Guid AccountId, string? AccountName, IReadOnlyList<string> Cultures,
    IReadOnlyList<string> Sections, IReadOnlyList<string> Categories, string TextTemplate, string CreatedBy, DateTimeOffset UpdatedAt,
    bool RequiresApproval = true, bool AuthorMayApprove = false, string Source = "story", int? TournamentId = null)
{
    public static RuleDto From(Core.Rules.SocialRule r, string? accountName = null) =>
        new(r.Id, r.Name, r.Enabled, r.AccountId, accountName, r.CultureList, r.SectionList, r.CategoryList, r.TextTemplate, r.CreatedBy, r.UpdatedAt, r.RequiresApproval, r.AuthorMayApprove, r.Source, r.TournamentId);
}
