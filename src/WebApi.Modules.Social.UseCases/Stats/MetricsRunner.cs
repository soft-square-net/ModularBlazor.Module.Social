using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Stats;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Stats;

/// <summary>The totals of one fresh read, announced as an integration event: counts only, nothing about a person.</summary>
public sealed record MetricSnapshot(Guid PostId, string StoryId, string Network, long? Views, long? Likes, long? Shares, long? Comments, DateTimeOffset FetchedAt);

public static class StatsEvents
{
    public const string Snapshot = "social.metrics-snapshot.v1";
}

/// <summary>When to read a post again: by its age (fresh posts often, old ones rarely), and never once it is older than the limit.</summary>
public static class MetricSchedule
{
    public static DateTimeOffset? Next(DateTimeOffset postedAt, DateTimeOffset now, StatsOptions o)
    {
        var age = now - postedAt;
        if (age > TimeSpan.FromDays(Math.Max(1, o.MaxAgeDays))) return null;
        var minutes = age < TimeSpan.FromDays(1) ? o.FreshMinutes : age < TimeSpan.FromDays(7) ? o.WeekMinutes : age < TimeSpan.FromDays(30) ? o.MonthMinutes : o.OldMinutes;
        return now.AddMinutes(Math.Max(1, minutes));
    }

    /// <summary>The wait after the <paramref name="failures"/>th failure in a row: base times 2 to the power of the failures before, up to the maximum.</summary>
    public static TimeSpan Backoff(int failures, StatsOptions o)
    {
        var minutes = Math.Max(1, o.BackoffBaseMinutes) * Math.Pow(2, Math.Clamp(failures - 1, 0, 20));
        return TimeSpan.FromMinutes(Math.Min(minutes, Math.Max(1, o.BackoffMaxMinutes)));
    }
}

/// <summary>
/// What a network may be asked: calls or quota units per quota day (YouTube, Facebook, Instagram), or the estimated spend per calendar month in micro-dollars (X, whose
/// cap is 0 = blocked by default). Telegram is not limited here.
/// </summary>
public sealed class UsageBudget(IRepository<ApiUsage> usage, IOptions<SocialOptions> options, TimeProvider clock)
{
    public long LimitOf(string network) => network switch
    {
        SocialNetworkKeys.YouTube => options.Value.Stats.YouTubeDailyUnits,
        SocialNetworkKeys.Facebook => options.Value.Stats.FacebookDailyCalls,
        SocialNetworkKeys.Instagram => options.Value.Stats.InstagramDailyCalls,
        SocialNetworkKeys.X => options.Value.X.MonthlyCapMicro,
        _ => long.MaxValue
    };

    /// <summary>The period the limit counts in: a quota day, or a calendar month (UTC) for X.</summary>
    public string Today() => Period(SocialNetworkKeys.YouTube);

    public string Period(string network)
    {
        var now = clock.GetUtcNow();
        return network == SocialNetworkKeys.X ? now.ToString("yyyy-MM") : now.AddHours(options.Value.Stats.QuotaDayOffsetHours).ToString("yyyy-MM-dd");
    }

    public async Task<long> UsedAsync(string network, CancellationToken ct) =>
        (await usage.FirstOrDefaultAsync(new UsageOfDaySpec(network, Period(network)), ct))?.Units ?? 0;

    /// <summary>Takes <paramref name="units"/> from the period's budget; false (and nothing taken) when it would pass the limit (a limit of 0 allows nothing).</summary>
    public async Task<bool> TryReserveAsync(string network, long units, CancellationToken ct)
    {
        var limit = LimitOf(network);
        if (limit == long.MaxValue) return true;
        var period = Period(network);
        var row = await usage.FirstOrDefaultAsync(new UsageOfDaySpec(network, period), ct);
        if ((row?.Units ?? 0) + units > limit) return false;
        if (row is null) { row = ApiUsage.Start(network, period); row.Add(units); await usage.AddAsync(row, ct); }
        else { row.Add(units); await usage.UpdateAsync(row, ct); }
        return true;
    }

    /// <summary>Gives back what a call that did not go through had reserved.</summary>
    public async Task RefundAsync(string network, long units, CancellationToken ct)
    {
        if (LimitOf(network) == long.MaxValue) return;
        if (await usage.FirstOrDefaultAsync(new UsageOfDaySpec(network, Period(network)), ct) is { } row) { row.Add(-units); await usage.UpdateAsync(row, ct); }
    }
}

/// <summary>Deletes the comments read for a post (a takedown, an unpublished story, a person's request) and, for a takedown, stops reading it.</summary>
public sealed class CommentPurger(IRepository<SocialComment> comments, IRepository<SocialMetric> metrics, AuditTrail audit)
{
    public async Task<int> PurgeAsync(SocialPost post, string reason, bool stopReading, CancellationToken ct)
    {
        var found = await comments.ListAsync(new CommentsOfPostSpec(post.Id, tracked: true), ct);
        if (found.Count > 0) await comments.DeleteRangeAsync(found, ct);
        if (stopReading && await metrics.FirstOrDefaultAsync(new MetricByPostSpec(post.Id), ct) is { } metric) { metric.Stop(); await metrics.UpdateAsync(metric, ct); }
        if (found.Count > 0) await audit.RecordAsync(AuditActions.CommentsPurged, post.AccountId, post.Id, $"{found.Count} comments deleted ({reason})", ct);
        return found.Count;
    }
}

/// <summary>
/// Reads the numbers and comments back for the posts that are due, for the current tenant. Each metric row is claimed under a lease
/// (<c>Version</c> is the concurrency token, so two replicas never read one post twice), a failure backs off exponentially, a network's
/// rate limit is obeyed, and the calls of a quota day are counted against the settings. A token is revealed for the one call and never
/// logged; comments are read only (nothing is ever sent back).
/// </summary>
public sealed class MetricsRunner(IRepository<SocialMetric> metrics, IRepository<SocialPost> posts, IRepository<SocialAccount> accounts, IRepository<SocialComment> comments,
    SocialNetworks networks, SocialSecrets secrets, UsageBudget budget, AuditTrail audit, Accounts.AccountCredentials credentials, IIntegrationEvents events, IOptions<SocialOptions> options, TimeProvider clock,
    ILogger<MetricsRunner> log)
{
    public async Task<int> RunDueAsync(string owner, CancellationToken ct)
    {
        var s = options.Value.Stats;
        var now = clock.GetUtcNow();
        await EnsureRowsAsync(now, ct);
        await PruneAsync(now, ct);

        var read = 0;
        foreach (var due in await metrics.ListAsync(new DueMetricsSpec(now, Math.Max(1, s.BatchSize)), ct))
        {
            ct.ThrowIfCancellationRequested();
            if (!due.TryClaim(owner, now, now.AddSeconds(Math.Max(10, s.LeaseSeconds)))) continue;
            try { await metrics.UpdateAsync(due, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogInformation("Metric {Metric} was claimed by another replica", due.Id); continue; }
            if (await ReadOneAsync(due, now, ct)) read++;
        }
        return read;
    }

    /// <summary>A post that is on the network and has no metric row gets one, due now.</summary>
    private async Task EnsureRowsAsync(DateTimeOffset now, CancellationToken ct)
    {
        var s = options.Value.Stats;
        var known = (await metrics.ListAsync(new AllMetricsSpec(), ct)).Select(m => m.PostId).ToHashSet();
        var fresh = (await posts.ListAsync(new PostedSinceSpec(now.AddDays(-Math.Max(1, s.MaxAgeDays))), ct)).Where(p => !known.Contains(p.Id)).Take(Math.Max(1, s.BatchSize) * 5).ToList();
        if (fresh.Count > 0) await metrics.AddRangeAsync(fresh.Select(p => SocialMetric.Start(p.Id, p.Network, now)), ct);
    }

    private async Task PruneAsync(DateTimeOffset now, CancellationToken ct)
    {
        var days = options.Value.Stats.CommentRetentionDays;
        if (days <= 0) return;
        var old = await comments.ListAsync(new CommentOlderThanSpec(now.AddDays(-days), 500), ct);
        if (old.Count == 0) return;
        await comments.DeleteRangeAsync(old, ct);
        await audit.RecordAsync(AuditActions.CommentsPruned, null, null, $"{old.Count} comments older than {days} days deleted", ct);
    }

    private async Task<bool> ReadOneAsync(SocialMetric metric, DateTimeOffset now, CancellationToken ct)
    {
        var s = options.Value.Stats;
        var post = await posts.FirstOrDefaultAsync(new PostByIdSpec(metric.PostId), ct);
        if (post is null || post.State != SocialPostState.Posted || post.ExternalId is null || post.PostedAt is null)
        {
            metric.Stop(); await metrics.UpdateAsync(metric, ct); return false; // gone, deleted or not on the network
        }
        var provider = networks.Get(post.Network);
        if (provider is null || !provider.SupportsStats)
        {
            metric.MarkUnsupported("This network gives no numbers for a post to read back."); await metrics.UpdateAsync(metric, ct); return false;
        }
        var account = await accounts.FirstOrDefaultAsync(new AccountByIdSpec(post.AccountId), ct);
        if (account is null || !account.CanPublish)
        {
            metric.Failed("The account is not connected.", now + MetricSchedule.Backoff(metric.FailedAttempts + 1, s)); await metrics.UpdateAsync(metric, ct); return false;
        }

        long statsCost = post.Network switch { SocialNetworkKeys.YouTube => s.YouTubeStatsCost, SocialNetworkKeys.X => options.Value.X.ReadCostMicro, _ => 1 };
        if (!await budget.TryReserveAsync(post.Network, statsCost, ct))
        {
            metric.Defer(post.Network == SocialNetworkKeys.X
                ? "X reading is blocked: the monthly spend cap is not set (Social:X:MonthlySpendCapUsd) or is used up."
                : $"Today's budget for {post.Network} is used up ({budget.LimitOf(post.Network)}).", now.AddHours(post.Network == SocialNetworkKeys.X ? 6 : 1));
            await metrics.UpdateAsync(metric, ct); return false;
        }

        string token;
        try { token = await secrets.RevealTokenAsync(account.Id, account.SecretRef!, ct); }
        catch (System.Security.Cryptography.CryptographicException)
        {
            await FailAsync(metric, account, new NetworkError(NetworkErrorKind.Token, "The stored token cannot be read any more; connect the account again."), now, ct); return false;
        }

        var stats = await provider.ReadStatsAsync(new StatsRequest(token, account.ExternalId, post.ExternalId), ct);
        await credentials.SaveRotatedAsync(account, ct); // a network that rotates its credential (X) used the old one up
        if (!stats.Ok) { await FailAsync(metric, account, stats.Error!, now, ct); return false; }

        var s2 = stats.Value!;
        var readComments = s.ReadComments && provider.SupportsComments && (post.UnpublishedAt is null || !s.PurgeCommentsOnUnpublish) && (s2.Comments ?? 1) > 0;
        if (readComments)
            await ReadCommentsAsync(post, account, provider, token, now, ct);

        metric.Fetched(s2.Views, s2.Likes, s2.Shares, s2.Comments, now, MetricSchedule.Next(post.PostedAt.Value, now, s));
        if (s.PublishSnapshots) events.Publish(StatsEvents.Snapshot, new MetricSnapshot(post.Id, post.StoryId, post.Network, s2.Views, s2.Likes, s2.Shares, s2.Comments, now), subject: $"post:{post.Id}");
        await metrics.UpdateAsync(metric, ct);
        return true;
    }

    private async Task ReadCommentsAsync(SocialPost post, SocialAccount account, ISocialNetwork provider, string token, DateTimeOffset now, CancellationToken ct)
    {
        var s = options.Value.Stats;
        var known = (await comments.ListAsync(new CommentsOfPostSpec(post.Id), ct)).Select(c => c.ExternalId).ToHashSet(StringComparer.Ordinal);
        string? cursor = null;
        for (var page = 0; page < Math.Max(1, s.MaxCommentPagesPerRun); page++)
        {
            long cost = post.Network == SocialNetworkKeys.YouTube ? s.YouTubeCommentsCost : 1;
            if (!await budget.TryReserveAsync(post.Network, cost, ct)) return;
            var batch = await provider.ReadCommentsAsync(new CommentsRequest(token, account.ExternalId, post.ExternalId!, cursor, Math.Clamp(s.CommentPageSize, 1, 100)), ct);
            if (!batch.Ok)
            {
                log.LogWarning("Comments of post {Post} could not be read ({Kind})", post.Id, batch.Error!.Kind); // a failure here does not fail the numbers
                return;
            }
            var made = new List<SocialComment>();
            foreach (var c in batch.Value!.Comments)
            {
                if (s.CommentRetentionDays > 0 && c.PostedAt < now.AddDays(-s.CommentRetentionDays)) continue; // past the retention: not stored again after it was pruned
                if (!known.Add(c.ExternalId)) continue;
                try { made.Add(SocialComment.Read(post.Id, post.Network, c.ExternalId, c.ParentExternalId, c.AuthorName, c.Text, c.PostedAt, now)); }
                catch (DomainException) { } // a comment without a usable id is skipped
            }
            made.RemoveAll(c => string.IsNullOrEmpty(c.Text));
            if (made.Count > 0) await comments.AddRangeAsync(made, ct);
            if (made.Count == 0 || batch.Value.NextCursor is null) return; // nothing new on this page: older ones were read before
            cursor = batch.Value.NextCursor;
        }
    }

    private async Task FailAsync(SocialMetric metric, SocialAccount account, NetworkError error, DateTimeOffset now, CancellationToken ct)
    {
        var s = options.Value.Stats;
        var wait = MetricSchedule.Backoff(metric.FailedAttempts + 1, s);
        if (error.RetryAfter is { } asked && asked > wait) wait = asked;
        metric.Failed(error.Message, now + wait);
        if (error.Kind == NetworkErrorKind.Rejected && metric.FailedAttempts >= 6) metric.Stop(); // refused again and again: stop asking
        await metrics.UpdateAsync(metric, ct);
        if (error.Kind == NetworkErrorKind.Token)
        {
            account.MarkNeedsReconnect(error.Message);
            await accounts.UpdateAsync(account, ct);
            await audit.RecordAsync(AuditActions.AccountNeedsReconnect, account.Id, null, error.Message, ct);
        }
    }
}
