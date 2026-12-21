namespace soft.square.net.WebApi.Modules.Social.Core.Posts;

public enum SocialPostState
{
    /// <summary>Sent to the network; no answer yet. A crash here leaves it: check the network before trying again.</summary>
    Posting = 0,
    Posted = 1,
    Failed = 2,
    /// <summary>Taken down on the network again.</summary>
    Deleted = 3,
    /// <summary>Made by a rule (or kept back): waits for a person to send, edit or schedule it. Nothing is sent by itself.</summary>
    Draft = 4,
    /// <summary>Waits for <see cref="SocialPost.DueAt"/>; the scheduler sends it (under a lease) when it is due.</summary>
    Scheduled = 5,
    /// <summary>Stopped by a person before it was sent. Kept in the history; it can still be sent by hand.</summary>
    Cancelled = 6
}

public static class StoryEventKinds
{
    public const string Updated = "updated";
    public const string Unpublished = "unpublished";
}

public static class PostSources
{
    public const string Manual = "manual";
    public const string Rule = "rule";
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

    /// <summary>Where it came from: <see cref="PostSources.Manual"/> (Post now) or <see cref="PostSources.Rule"/>.</summary>
    public string Source { get; private set; } = PostSources.Manual;
    public Guid? RuleId { get; private set; }
    /// <summary>When a scheduled post is due.</summary>
    public DateTimeOffset? DueAt { get; private set; }
    /// <summary>Which scheduler replica holds the post, and until when (a lease: a crashed replica's claim runs out).</summary>
    public string? LeaseOwner { get; private set; }
    public DateTimeOffset? LeaseUntil { get; private set; }
    /// <summary>The highest story event version applied (Content's post version only grows: an older event is dropped).</summary>
    public int LastEventVersion { get; private set; }
    /// <summary>Set when the story was taken down after this post was made. The post is not deleted; the queue shows the flag.</summary>
    public DateTimeOffset? UnpublishedAt { get; private set; }
    /// <summary>Set when the live story changed while this post was still unsent: check the text again.</summary>
    public DateTimeOffset? StoryChangedAt { get; private set; }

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

    /// <summary>A draft a rule made: nothing is sent until a person acts. The link already carries the UTM tags.</summary>
    public static SocialPost Draft(string storyId, string revision, string culture, string network, Guid accountId, string text, string linkUrl,
        string? imageUrl, Guid ruleId, int eventVersion, DateTimeOffset now)
    {
        var post = Begin(storyId, revision, culture, network, accountId, text, linkUrl, imageUrl, "rule", null, now);
        post.State = SocialPostState.Draft;
        post.Attempts = 0;
        post.Source = PostSources.Rule;
        post.RuleId = ruleId;
        post.LastEventVersion = eventVersion;
        return post;
    }

    /// <summary>Another try of a failed post, or the send of a draft, a scheduled or a cancelled one, with the text as it is now.</summary>
    public void Retry(string text, string linkUrl, string? imageUrl, string by, string? actedBy)
    {
        if (State is not (SocialPostState.Failed or SocialPostState.Draft or SocialPostState.Scheduled or SocialPostState.Cancelled))
            throw new DomainException("Only a failed, draft, scheduled or cancelled post can be sent.");
        SetContent(text, linkUrl, imageUrl);
        State = SocialPostState.Posting;
        Error = null;
        DueAt = null;
        ClearLease();
        Attempts++;
        CreatedBy = by;
        ActedBy = actedBy;
        Version++;
    }

    /// <summary>Changes the text of a post that is not sent yet (edit before send).</summary>
    public void Edit(string text)
    {
        if (State is not (SocialPostState.Draft or SocialPostState.Scheduled or SocialPostState.Failed or SocialPostState.Cancelled))
            throw new DomainException("Only a post that is not sent can be edited.");
        SetContent(text, LinkUrl, ImageUrl);
        Version++;
    }

    /// <summary>Sends it later: <paramref name="by"/> is the person who answers for it (their right to post to the account is checked now and again when it goes out).</summary>
    public void Schedule(DateTimeOffset dueAt, string by, string? actedBy)
    {
        if (State is not (SocialPostState.Draft or SocialPostState.Scheduled or SocialPostState.Failed or SocialPostState.Cancelled))
            throw new DomainException("Only a draft, scheduled, failed or cancelled post can be scheduled.");
        State = SocialPostState.Scheduled;
        DueAt = dueAt;
        CreatedBy = by;
        ActedBy = actedBy;
        Error = null;
        ClearLease();
        Version++;
    }

    public void Cancel()
    {
        if (State is not (SocialPostState.Draft or SocialPostState.Scheduled or SocialPostState.Failed))
            throw new DomainException("Only a draft, scheduled or failed post can be cancelled.");
        State = SocialPostState.Cancelled;
        DueAt = null;
        ClearLease();
        Version++;
    }

    /// <summary>
    /// The scheduler's claim: a scheduled post that is due and whose lease is free or has run out is held by
    /// <paramref name="owner"/> until <paramref name="until"/>. <see cref="Version"/> is the concurrency token, so when two
    /// replicas claim the same row only one save succeeds.
    /// </summary>
    public bool TryClaim(string owner, DateTimeOffset now, DateTimeOffset until)
    {
        if (State != SocialPostState.Scheduled || DueAt is not { } due || due > now) return false;
        if (LeaseUntil is { } held && held > now && LeaseOwner != owner) return false;
        LeaseOwner = owner;
        LeaseUntil = until;
        Version++;
        return true;
    }

    /// <summary>The claimed post goes out now (the lease holder only).</summary>
    public void BeginScheduledSend(string owner)
    {
        if (State != SocialPostState.Scheduled || LeaseOwner != owner) throw new DomainException("Only the lease holder can send a scheduled post.");
        State = SocialPostState.Posting;
        Attempts++;
        Error = null;
        Version++;
    }

    /// <summary>A scheduled send failed for a reason that may pass (network down, rate limit): try again at <paramref name="dueAt"/>.</summary>
    public void Reschedule(DateTimeOffset dueAt, string error)
    {
        if (State != SocialPostState.Posting) throw new DomainException("Only a post being sent can be rescheduled.");
        State = SocialPostState.Scheduled;
        DueAt = dueAt;
        Error = error.Length <= ErrorLength ? error : error[..ErrorLength];
        ClearLease();
        Version++;
    }

    /// <summary>
    /// The story changed or came down (Content's events). Only the highest version counts, so a late or repeated event does
    /// nothing. An unpublished story is flagged on every post of it, sent or not, and never deleted; one that was scheduled is
    /// held back as a draft. An update only flags what is not sent yet. Returns whether anything changed.
    /// </summary>
    public bool NoteStoryEvent(string kind, int eventVersion, DateTimeOffset now)
    {
        if (eventVersion <= LastEventVersion) return false;
        LastEventVersion = eventVersion;
        if (kind == StoryEventKinds.Unpublished)
        {
            UnpublishedAt = now;
            if (State == SocialPostState.Scheduled) { State = SocialPostState.Draft; DueAt = null; ClearLease(); }
        }
        else if (State is SocialPostState.Draft or SocialPostState.Scheduled) StoryChangedAt = now;
        Version++;
        return true;
    }

    private void ClearLease() { LeaseOwner = null; LeaseUntil = null; }

    public void MarkPosted(string externalId, string? externalUrl, DateTimeOffset now)
    {
        if (State != SocialPostState.Posting) throw new DomainException("Only a post being sent can be marked posted.");
        ClearLease();
        DueAt = null;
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
        ClearLease();
        DueAt = null;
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
