namespace soft.square.net.WebApi.Modules.Social.Core.Posts;

public enum SocialPostState
{
    /// <summary>Sent to the network; no answer yet. A crash here leaves it: check the network before trying again.</summary>
    Posting = 0,
    Posted = 1,
    Failed = 2,
    /// <summary>Taken down on the network again.</summary>
    Deleted = 3
}

/// <summary>
/// One story posted (or being posted) to one account. The row is the idempotency record: <see cref="IdempotencyKey"/> is
/// unique per story version, network and account, so a repeated click, a retry or a duplicate event never posts twice.
/// The text is stored as it was sent (audit).
/// </summary>
public sealed class SocialPost : AggregateRoot<Guid>, ITenantOwned
{
    public const int StoryIdLength = 64;
    public const int RevisionLength = 40;
    public const int CultureLength = 20;
    public const int TextLength = 4000;
    public const int UrlLength = 2000;
    public const int KeyLength = 300;
    public const int ErrorLength = 500;
    public const int ExternalIdLength = 200;

    private SocialPost() { } // EF Core

    public string TenantId { get; set; } = "";
    /// <summary>The story's public id (Content's <c>PublicId</c>).</summary>
    public string StoryId { get; private set; } = "";
    /// <summary>Which version of the story: when the live version was published (Content's public read has no version number).</summary>
    public string Revision { get; private set; } = "";
    public string Culture { get; private set; } = "";
    public string Network { get; private set; } = "";
    public Guid AccountId { get; private set; }
    public SocialPostState State { get; private set; }
    public string Text { get; private set; } = "";
    public string LinkUrl { get; private set; } = "";
    public string? ImageUrl { get; private set; }
    public string IdempotencyKey { get; private set; } = "";
    public string? ExternalId { get; private set; }
    public string? ExternalUrl { get; private set; }
    public string? Error { get; private set; }
    public int Attempts { get; private set; }
    public string CreatedBy { get; private set; } = "";
    /// <summary>The person really acting when <see cref="CreatedBy"/> was impersonated; else null.</summary>
    public string? ActedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? PostedAt { get; private set; }
    public DateTimeOffset? DeletedAt { get; private set; }
    public int Version { get; private set; }

    /// <summary>One post per story version, network and account.</summary>
    public static string KeyOf(string storyId, string revision, string network, Guid accountId) =>
        $"{storyId}|{revision}|{network}|{accountId:N}";

    public static SocialPost Begin(string storyId, string revision, string culture, string network, Guid accountId, string text, string linkUrl,
        string? imageUrl, string by, string? actedBy, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(storyId) || storyId.Length > StoryIdLength) throw new DomainException("A post needs its story.");
        if (!SocialNetworkKeys.IsKnown(network)) throw new DomainException($"Unknown network '{network}'.");
        var post = new SocialPost
        {
            Id = Guid.NewGuid(), StoryId = storyId, Revision = revision, Culture = culture, Network = network, AccountId = accountId,
            IdempotencyKey = KeyOf(storyId, revision, network, accountId), CreatedBy = by, ActedBy = actedBy, CreatedAt = now,
            State = SocialPostState.Posting, Attempts = 1
        };
        post.SetContent(text, linkUrl, imageUrl);
        return post;
    }

    /// <summary>Another try of a failed post, with the text as it is now.</summary>
    public void Retry(string text, string linkUrl, string? imageUrl, string by, string? actedBy)
    {
        if (State != SocialPostState.Failed) throw new DomainException("Only a failed post can be tried again.");
        SetContent(text, linkUrl, imageUrl);
        State = SocialPostState.Posting;
        Error = null;
        Attempts++;
        CreatedBy = by;
        ActedBy = actedBy;
        Version++;
    }

    public void MarkPosted(string externalId, string? externalUrl, DateTimeOffset now)
    {
        if (State != SocialPostState.Posting) throw new DomainException("Only a post being sent can be marked posted.");
        State = SocialPostState.Posted;
        ExternalId = externalId;
        ExternalUrl = externalUrl;
        PostedAt = now;
        Error = null;
        Version++;
    }

    public void MarkFailed(string error)
    {
        if (State != SocialPostState.Posting) throw new DomainException("Only a post being sent can fail.");
        State = SocialPostState.Failed;
        Error = error.Length <= ErrorLength ? error : error[..ErrorLength];
        Version++;
    }

    public void MarkDeleted(DateTimeOffset now)
    {
        if (State != SocialPostState.Posted) throw new DomainException("Only a posted post can be deleted on the network.");
        State = SocialPostState.Deleted;
        DeletedAt = now;
        Version++;
    }

    private void SetContent(string text, string linkUrl, string? imageUrl)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new DomainException("A post needs its text.");
        if (text.Length > TextLength) throw new DomainException($"The text is too long to keep (at most {TextLength} characters).");
        if (!Uri.TryCreate(linkUrl, UriKind.Absolute, out var link) || link.Scheme is not ("http" or "https"))
            throw new DomainException("A post needs the story's full address (http or https).");
        if (imageUrl is not null && (!Uri.TryCreate(imageUrl, UriKind.Absolute, out var image) || image.Scheme is not ("http" or "https")))
            throw new DomainException("The image must be a full http or https address.");
        Text = text;
        LinkUrl = linkUrl;
        ImageUrl = imageUrl;
    }
}
