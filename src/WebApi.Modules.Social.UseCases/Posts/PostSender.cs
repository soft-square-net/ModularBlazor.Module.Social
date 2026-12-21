using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Posts;

/// <summary>
/// The one place a post goes out: reveals the token for the one call, calls the provider, stores the result as sent and
/// audits it. Shared by Post now, sending a draft and the scheduler. A scheduled send passes <c>retryAt</c> to say when a
/// failure that may pass (network down, rate limit) is tried again; without it a failure is final (the post is marked failed
/// and the editor decides).
/// </summary>
public sealed class PostSender(SocialSecrets secrets, IRepository<SocialAccount> accounts, IRepository<SocialPost> posts, AuditTrail audit,
    IOptions<SocialOptions> options, TimeProvider clock)
{
    public async Task<Result<PostDto>> SendAsync(SocialPost post, SocialAccount account, ISocialNetwork provider, CancellationToken ct, bool scheduled = false)
    {
        string token;
        try { token = await secrets.RevealTokenAsync(account.Id, account.SecretRef!, ct); }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // The key ring no longer opens it: the account has to be connected again.
            return await FailAsync(post, account, new NetworkError(NetworkErrorKind.Token, "The stored token cannot be read any more; connect the account again."), false, ct);
        }

        var outcome = await provider.PublishAsync(new PublishRequest(token, account.ExternalId, post.Text, post.LinkUrl, post.ImageUrl, post.Culture), ct);
        if (!outcome.Ok) return await FailAsync(post, account, outcome.Error!, scheduled, ct);

        post.MarkPosted(outcome.Value!.ExternalId, outcome.Value.Url, clock.GetUtcNow());
        await posts.UpdateAsync(post, ct);
        await audit.RecordAsync(AuditActions.PostSent, account.Id, post.Id, $"{post.Network}: story {post.StoryId}", ct);
        return PostDto.From(post, account.DisplayName);
    }

    public async Task<Result<PostDto>> FailAsync(SocialPost post, SocialAccount account, NetworkError error, bool scheduled, CancellationToken ct)
    {
        var scheduler = options.Value.Scheduler;
        var transient = error.Kind is NetworkErrorKind.Unavailable or NetworkErrorKind.RateLimited;
        if (scheduled && transient && post.Attempts < scheduler.MaxAttempts)
        {
            var wait = TimeSpan.FromMinutes(Math.Max(1, scheduler.RetryMinutes) * post.Attempts);
            if (error.RetryAfter is { } asked && asked > wait) wait = asked;
            post.Reschedule(clock.GetUtcNow() + wait, error.Message);
            await posts.UpdateAsync(post, ct);
            await audit.RecordAsync(AuditActions.PostRetryScheduled, account.Id, post.Id, $"{error.Kind}: {error.Message} (try {post.Attempts + 1} at {post.DueAt:u})", ct);
            return PostDto.From(post, account.DisplayName);
        }

        post.MarkFailed(error.Message);
        await posts.UpdateAsync(post, ct);
        await audit.RecordAsync(AuditActions.PostFailed, account.Id, post.Id, $"{error.Kind}: {error.Message}", ct);
        if (error.Kind == NetworkErrorKind.Token)
        {
            account.MarkNeedsReconnect(error.Message);
            await accounts.UpdateAsync(account, ct);
            await audit.RecordAsync(AuditActions.AccountNeedsReconnect, account.Id, null, error.Message, ct);
        }
        return PostDto.From(post, account.DisplayName); // saved as failed: the list shows why, and posting again retries it
    }
}
