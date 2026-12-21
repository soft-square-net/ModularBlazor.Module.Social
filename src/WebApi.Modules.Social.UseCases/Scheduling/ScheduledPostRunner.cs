using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases.Posts;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Scheduling;

/// <summary>
/// Sends the scheduled posts that are due, for the current tenant. Each post is first claimed under a lease (owner and
/// expiry in the row; <c>Version</c> is the concurrency token, so when two replicas pick the same post only one save wins),
/// so a post goes out once however many replicas run. A claim that was not released (a crash) is free again when its lease
/// runs out; the post is then sent again only if it was still Scheduled: one that reached Posting is left for a person to check.
/// A failure that may pass (network down, rate limit) is tried again later, up to <c>Scheduler:MaxAttempts</c>.
/// </summary>
public sealed class ScheduledPostRunner(IRepository<SocialPost> posts, IRepository<SocialAccount> accounts, SocialNetworks networks, PostSender sender,
    IOptions<SocialOptions> options, TimeProvider clock, ILogger<ScheduledPostRunner> log)
{
    public async Task<int> RunDueAsync(string owner, CancellationToken ct)
    {
        var scheduler = options.Value.Scheduler;
        var now = clock.GetUtcNow();
        var sent = 0;
        foreach (var due in await posts.ListAsync(new DuePostsSpec(now, Math.Max(1, scheduler.BatchSize)), ct))
        {
            ct.ThrowIfCancellationRequested();
            if (!due.TryClaim(owner, now, now.AddSeconds(Math.Max(10, scheduler.LeaseSeconds)))) continue;
            try { await posts.UpdateAsync(due, ct); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogInformation("Post {Post} was claimed by another replica", due.Id); // the concurrency token refused our save
                continue;
            }

            due.BeginScheduledSend(owner);
            await posts.UpdateAsync(due, ct);
            var account = await accounts.FirstOrDefaultAsync(new AccountByIdSpec(due.AccountId), ct);
            var provider = networks.Get(due.Network);
            if (account is null || provider is null || !account.CanPublish || !account.MayPost(due.CreatedBy))
            {
                // Not retried: connecting the account again or changing who may post is a person's decision.
                await sender.FailAsync(due, account ?? throw new InvalidOperationException("The account of a scheduled post is gone."),
                    new NetworkError(NetworkErrorKind.Rejected, "The account is not connected, or the person who scheduled this may no longer post to it."), false, ct);
                continue;
            }
            var result = await sender.SendAsync(due, account, provider, ct, scheduled: true);
            if (result.IsSuccess && due.State == SocialPostState.Posted) sent++;
        }
        return sent;
    }
}
