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
    Cancelled = 6,
    /// <summary>Waits for an approver's decision (a workflow run asks "approve or reject"). Not editable, not sendable.</summary>
    PendingApproval = 7,
    /// <summary>Approved: sendable and schedulable. Editing the text takes the approval back.</summary>
    Approved = 8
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
    /// <summary>Copied from the rule: the post may go out only after an approver approved this text.</summary>
    public bool RequiresApproval { get; private set; }
    /// <summary>Copied from the rule: whether the person who submitted it may also approve it.</summary>
    public bool AuthorMayApprove { get; private set; }
    /// <summary>The story's unit (Content's <c>unitId</c>): the scope approvers are looked for in. Null: no approver can be found.</summary>
    public Guid? UnitId { get; private set; }
    /// <summary>Which submission the workflow was told about (the workflow event's occurrence); a new submission has a new one.</summary>
    public string? ApprovalOccurrence { get; private set; }
    /// <summary>The workflow run that asked for the decision; set when the engine confirmed the occurrence, cleared when it was decided.</summary>
    public string? ApprovalRunId { get; private set; }
    /// <summary>Who submitted it for approval (null: a rule did). With <see cref="AuthorMayApprove"/> false they cannot approve it.</summary>
    public string? SubmittedBy { get; private set; }
    public string? ApprovedBy { get; private set; }
    public DateTimeOffset? ApprovedAt { get; private set; }
    /// <summary>Why the last decision was a rejection; shown on the draft it came back as.</summary>
    public string? RejectionReason { get; private set; }
    public string? RejectedBy { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }

    public const int ReasonLength = 1000;

    /// <summary>No approval needed, or already given for this text.</summary>
    public bool Sendable => !RequiresApproval || ApprovedAt is not null;

    /// <summary>The workflow's record reference: <c>social:post:{id}</c>.</summary>
    public string RecordRef => $"social:post:{Id}";
    /// <summary>The part of the tenant that owns the record: the story's unit, else the tenant.</summary>
    public string Area => UnitId is { } unit ? UnitScope(unit) : "tenant";
    /// <summary>The record's access scopes (where approvers are looked for); empty without a unit.</summary>
    public IReadOnlyCollection<string> Scopes => UnitId is { } unit ? [UnitScope(unit)] : [];

    /// <summary>
    /// A unit's grant scope, written as Organization writes it (<c>UnitScopes.Of</c>): <c>unit:</c> and the id in the 32-digit
    /// form without dashes. A scope written any other way would match no grant, so no approver would be found.
    /// </summary>
    public static string UnitScope(Guid unitId) => $"unit:{unitId:N}";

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
        string? imageUrl, Guid ruleId, int eventVersion, DateTimeOffset now, bool requiresApproval = false, bool authorMayApprove = false, Guid? unitId = null)
    {
        var post = Begin(storyId, revision, culture, network, accountId, text, linkUrl, imageUrl, "rule", null, now);
        post.State = SocialPostState.Draft;
        post.Attempts = 0;
        post.Source = PostSources.Rule;
        post.RuleId = ruleId;
        post.LastEventVersion = eventVersion;
        post.RequiresApproval = requiresApproval;
        post.AuthorMayApprove = authorMayApprove;
        post.UnitId = unitId;
        return post;
    }

    /// <summary>A draft for a YouTube video, made by a person (the video's own details are in <c>PostVideo</c>). <c>Text</c> is the description.</summary>
    public static SocialPost VideoDraft(string storyId, string culture, Guid accountId, string description, string linkUrl, string by, string? actedBy,
        DateTimeOffset now, bool requiresApproval, bool authorMayApprove, Guid? unitId, string network = SocialNetworkKeys.YouTube)
    {
        // A story can have many videos: every draft is its own "version", so the idempotency key never joins two of them.
        var revision = "video-" + Guid.NewGuid().ToString("N")[..16];
        var post = Begin(storyId, revision, culture, network, accountId, description, linkUrl, null, by, actedBy, now);
        post.State = SocialPostState.Draft;
        post.Attempts = 0;
        post.RequiresApproval = requiresApproval;
        post.AuthorMayApprove = authorMayApprove;
        post.UnitId = unitId;
        return post;
    }

    /// <summary>
    /// Something that was approved changed besides the text (the video's title, tags, privacy or file): a new text needs a
    /// new approval, and so does this. A scheduled or approved post goes back to a draft. Only before it is sent.
    /// </summary>
    public void ContentChanged()
    {
        if (State is not (SocialPostState.Draft or SocialPostState.Scheduled or SocialPostState.Failed or SocialPostState.Cancelled or SocialPostState.Approved))
            throw new DomainException("Only a post that is not sent, and not waiting for approval, can be changed.");
        if (RequiresApproval)
        {
            ApprovedAt = null; ApprovedBy = null;
            if (State is SocialPostState.Scheduled or SocialPostState.Approved) { State = SocialPostState.Draft; DueAt = null; ClearLease(); }
        }
        Version++;
    }

    /// <summary>Another try of a failed post, or the send of a draft, a scheduled or a cancelled one, with the text as it is now.</summary>
    public void Retry(string text, string linkUrl, string? imageUrl, string by, string? actedBy)
    {
        if (State is not (SocialPostState.Failed or SocialPostState.Draft or SocialPostState.Scheduled or SocialPostState.Cancelled or SocialPostState.Approved))
            throw new DomainException("Only a failed, draft, approved, scheduled or cancelled post can be sent.");
        if (!Sendable) throw new DomainException("This post needs an approver's approval first.");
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
        if (State is not (SocialPostState.Draft or SocialPostState.Scheduled or SocialPostState.Failed or SocialPostState.Cancelled or SocialPostState.Approved))
            throw new DomainException("Only a post that is not sent, and not waiting for approval, can be edited.");
        var changed = !string.Equals(text, Text, StringComparison.Ordinal);
        SetContent(text, LinkUrl, ImageUrl);
        if (changed && RequiresApproval)
        {
            // A new text needs a new approval; what was scheduled or approved goes back to a draft.
            ApprovedAt = null; ApprovedBy = null;
            if (State is SocialPostState.Scheduled or SocialPostState.Approved) { State = SocialPostState.Draft; DueAt = null; ClearLease(); }
        }
        Version++;
    }

    /// <summary>Sends it later: <paramref name="by"/> is the person who answers for it (their right to post to the account is checked now and again when it goes out).</summary>
    public void Schedule(DateTimeOffset dueAt, string by, string? actedBy)
    {
        if (State is not (SocialPostState.Draft or SocialPostState.Scheduled or SocialPostState.Failed or SocialPostState.Cancelled or SocialPostState.Approved))
            throw new DomainException("Only a draft, approved, scheduled, failed or cancelled post can be scheduled.");
        if (!Sendable) throw new DomainException("This post needs an approver's approval first.");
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
        if (State is not (SocialPostState.Draft or SocialPostState.Scheduled or SocialPostState.Failed or SocialPostState.PendingApproval or SocialPostState.Approved))
            throw new DomainException("Only a draft, scheduled, failed or approved post, or one waiting for approval, can be cancelled.");
        State = SocialPostState.Cancelled;
        ApprovalRunId = null; // a decision that arrives later is refused (the record no longer has that run)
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
        else if (State is SocialPostState.Draft or SocialPostState.Scheduled or SocialPostState.PendingApproval or SocialPostState.Approved) StoryChangedAt = now;
        Version++;
        return true;
    }

    /// <summary>Asks for an approver's decision on this text: the post waits as <see cref="SocialPostState.PendingApproval"/>.</summary>
    /// <param name="occurrence">This submission's id (the workflow event's occurrence).</param>
    /// <param name="by">The person who submitted it; null when a rule did.</param>
    public void SubmitForApproval(string occurrence, string? by)
    {
        if (State is not (SocialPostState.Draft or SocialPostState.Failed or SocialPostState.Cancelled)) throw new DomainException("Only a draft, failed or cancelled post can be submitted for approval.");
        if (!RequiresApproval) throw new DomainException("This post needs no approval.");
        if (Sendable) throw new DomainException("This text is already approved.");
        State = SocialPostState.PendingApproval;
        ApprovalOccurrence = occurrence;
        ApprovalRunId = null;
        SubmittedBy = by;
        RejectionReason = null;
        RejectedBy = null;
        Error = null;
        DueAt = null;
        Version++;
    }

    /// <summary>The engine confirmed the submission and its run. Returns the run stored (the first one ever kept for it). No version change: the run is not a change of the post.</summary>
    public string? BindRun(string occurrence, string offeredRunId)
    {
        if (State != SocialPostState.PendingApproval || !string.Equals(occurrence, ApprovalOccurrence, StringComparison.Ordinal)) return null;
        return ApprovalRunId ??= offeredRunId;
    }

    public void Approve(string userId, DateTimeOffset now)
    {
        if (State != SocialPostState.PendingApproval) throw new DomainException("Only a post waiting for approval can be approved.");
        State = SocialPostState.Approved;
        ApprovedBy = userId;
        ApprovedAt = now;
        DecidedAt = now;
        RejectionReason = null;
        ApprovalRunId = null;
        Version++;
    }

    public void Reject(string userId, string reason, DateTimeOffset now)
    {
        if (State != SocialPostState.PendingApproval) throw new DomainException("Only a post waiting for approval can be rejected.");
        if (string.IsNullOrWhiteSpace(reason)) throw new DomainException("A rejection needs a reason.");
        State = SocialPostState.Draft;
        RejectionReason = reason.Trim().Length <= ReasonLength ? reason.Trim() : reason.Trim()[..ReasonLength];
        RejectedBy = userId;
        DecidedAt = now;
        ApprovedAt = null;
        ApprovedBy = null;
        ApprovalRunId = null;
        Version++;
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
