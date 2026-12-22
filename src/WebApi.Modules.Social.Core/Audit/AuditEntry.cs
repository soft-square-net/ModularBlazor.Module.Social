namespace soft.square.net.WebApi.Modules.Social.Core.Audit;

/// <summary>What the audit trail records.</summary>
public static class AuditActions
{
    public const string AccountConnected = "account.connected";
    public const string DeletionReceived = "deletion.received";
    public const string DeletionCompleted = "deletion.completed";
    public const string TokenRevoked = "token.revoked";
    public const string TokenRevokeQueued = "token.revoke-queued";
    public const string TokenRevokeAbandoned = "token.revoke-abandoned";
    public const string AccountDisconnected = "account.disconnected";
    public const string AccountPostersChanged = "account.posters-changed";
    public const string AccountTokenRotated = "account.token-rotated";
    public const string SpendCapBlocked = "post.spend-cap-blocked";
    public const string AccountNeedsReconnect = "account.needs-reconnect";
    public const string SettingsChanged = "settings.changed";
    public const string RuleCreated = "rule.created";
    public const string RuleChanged = "rule.changed";
    public const string RuleDeleted = "rule.deleted";
    public const string PostDrafted = "post.drafted";
    public const string RuleSkipped = "rule.skipped";
    public const string OwnAppSet = "app.own-set";
    public const string OwnAppRemoved = "app.own-removed";
    public const string PostScheduled = "post.scheduled";
    public const string PostCancelled = "post.cancelled";
    public const string PostRetryScheduled = "post.retry-scheduled";
    public const string PostStoryUnpublished = "post.story-unpublished";
    public const string PostSubmitted = "post.submitted";
    public const string PostApproved = "post.approved";
    public const string PostRejected = "post.rejected";
    public const string VideoDrafted = "video.drafted";
    public const string VideoChanged = "video.changed";
    public const string VideoUploadStarted = "video.upload-started";
    public const string VideoPrivateUntilAudit = "video.private-until-audit";
    public const string CommentsPurged = "comments.purged";
    public const string CommentsPruned = "comments.pruned";
    public const string PostSent = "post.sent";
    public const string PostFailed = "post.failed";
    public const string PostDeleted = "post.deleted";
}

/// <summary>
/// One line of the audit trail: who did what to which account or post, and when. Append-only. It never holds a token, a
/// secret reference or a response body: <see cref="Detail"/> is a short plain text.
/// </summary>
public sealed class AuditEntry : AggregateRoot<Guid>, ITenantOwned
{
    public const int ActionLength = 40;
    public const int DetailLength = 500;

    private AuditEntry() { } // EF Core

    public string TenantId { get; set; } = "";
    public DateTimeOffset At { get; private set; }
    public string UserId { get; private set; } = "";
    /// <summary>The person really acting when <see cref="UserId"/> was impersonated; else null.</summary>
    public string? ActorId { get; private set; }
    public string Action { get; private set; } = "";
    public Guid? AccountId { get; private set; }
    public Guid? PostId { get; private set; }
    public string? Detail { get; private set; }

    public static AuditEntry Record(string action, string userId, string? actorId, Guid? accountId, Guid? postId, string? detail, DateTimeOffset now) =>
        new()
        {
            Id = Guid.NewGuid(), At = now, UserId = userId, ActorId = actorId, Action = action, AccountId = accountId, PostId = postId,
            Detail = detail is null ? null : detail.Length <= DetailLength ? detail : detail[..DetailLength]
        };
}

public sealed class AuditPageSpec : Specification<AuditEntry>
{
    public AuditPageSpec(int page, int pageSize, Guid? accountId = null, Guid? postId = null)
    {
        if (accountId is { } a) Query.Where(e => e.AccountId == a);
        if (postId is { } p) Query.Where(e => e.PostId == p);
        Query.OrderByDescending(e => e.At).Skip((page - 1) * pageSize).Take(pageSize).AsNoTracking();
    }
}
