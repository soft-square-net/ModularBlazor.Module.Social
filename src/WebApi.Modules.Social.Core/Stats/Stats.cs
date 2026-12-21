using System.Text;

namespace soft.square.net.WebApi.Modules.Social.Core.Stats;

/// <summary>
/// The latest numbers a network gave for one post (one row per post), and when they were fetched. A count the network does not give
/// is null, never 0. Also the poller's bookkeeping for the post: when to look again, the lease, and the backoff after failures.
/// Counts are totals, not personal data.
/// </summary>
public sealed class SocialMetric : AggregateRoot<Guid>, ITenantOwned
{
    public const int ErrorLength = 500;

    private SocialMetric() { } // EF Core

    public string TenantId { get; set; } = "";
    public Guid PostId { get; private set; }
    public string Network { get; private set; } = "";
    public long? Views { get; private set; }
    public long? Likes { get; private set; }
    public long? Shares { get; private set; }
    public long? Comments { get; private set; }
    public DateTimeOffset? FetchedAt { get; private set; }
    /// <summary>When to look again; null: not polled (the network gives nothing for this kind of post, or the post is too old).</summary>
    public DateTimeOffset? NextFetchAt { get; private set; }
    public string? LeaseOwner { get; private set; }
    public DateTimeOffset? LeaseUntil { get; private set; }
    public int FailedAttempts { get; private set; }
    public string? LastError { get; private set; }
    /// <summary>Set when the network offers no read-back for it (for example Telegram's Bot API).</summary>
    public bool Unsupported { get; private set; }
    public int Version { get; private set; }

    public static SocialMetric Start(Guid postId, string network, DateTimeOffset now) =>
        new() { Id = Guid.NewGuid(), PostId = postId, Network = network, NextFetchAt = now };

    public bool TryClaim(string owner, DateTimeOffset now, DateTimeOffset until)
    {
        if (NextFetchAt is not { } due || due > now) return false;
        if (LeaseUntil is { } held && held > now && LeaseOwner != owner) return false;
        LeaseOwner = owner; LeaseUntil = until; Version++;
        return true;
    }

    public void Fetched(long? views, long? likes, long? shares, long? comments, DateTimeOffset now, DateTimeOffset? next)
    {
        Views = views; Likes = likes; Shares = shares; Comments = comments;
        FetchedAt = now; NextFetchAt = next; FailedAttempts = 0; LastError = null; Unsupported = false;
        Release();
    }

    /// <summary>A failed read: try again at <paramref name="next"/> (the backoff), keeping the numbers already known.</summary>
    public void Failed(string error, DateTimeOffset next)
    {
        FailedAttempts++; LastError = error.Length <= ErrorLength ? error : error[..ErrorLength]; NextFetchAt = next;
        Release();
    }

    /// <summary>Not now (a quota or budget is used up): look again at <paramref name="next"/>, without counting a failure.</summary>
    public void Defer(string reason, DateTimeOffset next)
    {
        LastError = reason.Length <= ErrorLength ? reason : reason[..ErrorLength]; NextFetchAt = next;
        Release();
    }

    /// <summary>The network gives nothing to read for this post: not polled again.</summary>
    public void MarkUnsupported(string reason)
    {
        Unsupported = true; NextFetchAt = null; LastError = reason.Length <= ErrorLength ? reason : reason[..ErrorLength];
        Release();
    }

    /// <summary>Stop polling (the post is gone, the story taken down or the post too old); the numbers stay as they were.</summary>
    public void Stop() { NextFetchAt = null; Release(); }

    /// <summary>Put back on the list (a person asked for a refresh).</summary>
    public void RefreshNow(DateTimeOffset now) { if (!Unsupported) { NextFetchAt = now; Version++; } }

    private void Release() { LeaseOwner = null; LeaseUntil = null; Version++; }
}

/// <summary>
/// A comment on a post, read back and kept <b>read-only</b>. The author is the display name exactly as the network gave it (null when it
/// did not); no id, picture or profile link of the commenter is kept. The text is stored without bidi overrides (see <see cref="TextClean"/>).
/// </summary>
public sealed class SocialComment : AggregateRoot<Guid>, ITenantOwned
{
    public const int AuthorLength = 200;
    public const int TextLength = 2000;
    public const int ExternalIdLength = 200;

    private SocialComment() { } // EF Core

    public string TenantId { get; set; } = "";
    public Guid PostId { get; private set; }
    public string Network { get; private set; } = "";
    public string ExternalId { get; private set; } = "";
    /// <summary>The id of the comment this one answers (a reply); null for a top-level comment.</summary>
    public string? ParentExternalId { get; private set; }
    public string? AuthorName { get; private set; }
    public string Text { get; private set; } = "";
    public DateTimeOffset PostedAt { get; private set; }
    public DateTimeOffset FetchedAt { get; private set; }

    public static SocialComment Read(Guid postId, string network, string externalId, string? parent, string? author, string text, DateTimeOffset postedAt, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(externalId) || externalId.Length > ExternalIdLength) throw new DomainException("A comment needs its id on the network.");
        return new SocialComment
        {
            Id = Guid.NewGuid(), PostId = postId, Network = network, ExternalId = externalId, ParentExternalId = parent is { Length: > 0 } && parent.Length <= ExternalIdLength ? parent : null,
            AuthorName = TextClean.Clip(author, AuthorLength), Text = TextClean.Clip(text, TextLength) ?? "", PostedAt = postedAt, FetchedAt = now
        };
    }
}

/// <summary>How many calls (or quota units) a network was asked for on one day: the poller stops at the setting's limit.</summary>
public sealed class ApiUsage : AggregateRoot<Guid>, ITenantOwned
{
    private ApiUsage() { } // EF Core
    public string TenantId { get; set; } = "";
    public string Network { get; private set; } = "";
    /// <summary>The network's quota day, as yyyy-MM-dd.</summary>
    public string Day { get; private set; } = "";
    /// <summary>Calls or quota units, or micro-dollars (millionths of a US dollar) for a spend cap: a long, so a cap of thousands of dollars fits.</summary>
    public long Units { get; private set; }
    public int Version { get; private set; }

    public static ApiUsage Start(string network, string day) => new() { Id = Guid.NewGuid(), Network = network, Day = day };
    public void Add(long units) { Units = Math.Max(0, Units + units); Version++; }
}

/// <summary>Cleans what a network sent before it is stored and shown.</summary>
public static class TextClean
{
    /// <summary>
    /// Trims, drops control characters and the bidirectional <em>override</em> and <em>embedding</em> controls (U+202A–U+202E, U+2066–U+2069)
    /// that could make a comment display as something else in a right-to-left page, and cuts at <paramref name="max"/> UTF-16 units without splitting
    /// a surrogate pair. Plain Arabic, marks (U+200E/F, U+061C) and emoji are kept. Null for nothing left.
    /// </summary>
    public static string? Clip(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var sb = new StringBuilder(Math.Min(text.Length, max));
        foreach (var c in text)
        {
            if (c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069') continue;
            if (char.IsControl(c) && c is not ('\n' or '\t')) continue;
            sb.Append(c);
        }
        var clean = sb.ToString().Trim();
        if (clean.Length > max) { clean = clean[..max]; if (char.IsHighSurrogate(clean[^1])) clean = clean[..^1]; }
        return clean.Length == 0 ? null : clean;
    }
}

public sealed class MetricByPostSpec : SingleResultSpecification<SocialMetric>
{
    public MetricByPostSpec(Guid postId) => Query.Where(m => m.PostId == postId);
}

public sealed class DueMetricsSpec : Specification<SocialMetric>
{
    public DueMetricsSpec(DateTimeOffset now, int take) =>
        Query.Where(m => m.NextFetchAt != null && m.NextFetchAt <= now && (m.LeaseUntil == null || m.LeaseUntil <= now)).OrderBy(m => m.NextFetchAt).Take(take);
}

public sealed class MetricsOfPostsSpec : Specification<SocialMetric>
{
    public MetricsOfPostsSpec(IReadOnlyCollection<Guid> postIds) => Query.Where(m => postIds.Contains(m.PostId)).AsNoTracking();
}

/// <summary>Every metric row's post id, to find posts that have none yet.</summary>
public sealed class AllMetricsSpec : Specification<SocialMetric>
{
    public AllMetricsSpec() => Query.AsNoTracking();
}

public sealed class CommentsOfPostSpec : Specification<SocialComment>
{
    public CommentsOfPostSpec(Guid postId, int? skip = null, int? take = null, bool tracked = false)
    {
        Query.Where(c => c.PostId == postId).OrderByDescending(c => c.PostedAt);
        if (skip is { } s) Query.Skip(s);
        if (take is { } t) Query.Take(t);
        if (!tracked) Query.AsNoTracking();
    }
}

public sealed class CommentOlderThanSpec : Specification<SocialComment>
{
    public CommentOlderThanSpec(DateTimeOffset before, int take) => Query.Where(c => c.PostedAt < before).Take(take);
}

public sealed class UsageOfDaySpec : SingleResultSpecification<ApiUsage>
{
    public UsageOfDaySpec(string network, string day) => Query.Where(u => u.Network == network && u.Day == day);
}
