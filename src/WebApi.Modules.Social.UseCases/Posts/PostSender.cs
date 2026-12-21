using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;
using soft.square.net.WebApi.Modules.Social.UseCases.Videos;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Posts;

/// <summary>
/// The one place a post goes out: reveals the token for the one call, calls the provider, stores the result as sent and
/// audits it. Shared by Post now, sending a draft and the scheduler. A scheduled send passes <c>retryAt</c> to say when a
/// failure that may pass (network down, rate limit) is tried again; without it a failure is final (the post is marked failed
/// and the editor decides).
/// </summary>
public sealed class PostSender(SocialSecrets secrets, IRepository<SocialAccount> accounts, IRepository<SocialPost> posts, AuditTrail audit,
    IOptions<SocialOptions> options, TimeProvider clock, IRepository<PostVideo> videos, IIntegrationEvents events, Accounts.AccountCredentials credentials,
    Stats.UsageBudget budget)
{
    public async Task<Result<PostDto>> SendAsync(SocialPost post, SocialAccount account, ISocialNetwork provider, CancellationToken ct, bool scheduled = false)
    {
        // X rotates its refresh token on every use: one call at a time per account (across replicas), and the account is reloaded so its token reference is the newest.
        await using var lease = await credentials.LockAsync(account, provider.RotatesCredential, ct);
        if (lease is null)
            return await FailAsync(post, account, new NetworkError(NetworkErrorKind.Unavailable, "Another call on this account is still running; try again in a moment."), scheduled, ct);

        string token;
        try { token = await secrets.RevealTokenAsync(account.Id, account.SecretRef!, ct); }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // The key ring no longer opens it: the account has to be connected again.
            return await FailAsync(post, account, new NetworkError(NetworkErrorKind.Token, "The stored token cannot be read any more; connect the account again."), false, ct);
        }

        PostVideo? video = null;
        VideoPublish? upload = null;
        if (SocialNetworkKeys.IsVideo(post.Network))
        {
            video = await videos.FirstOrDefaultAsync(new VideoByPostSpec(post.Id), ct);
            if (video is null) return await FailAsync(post, account, new NetworkError(NetworkErrorKind.Rejected, "This post has no video to upload."), false, ct);
            upload = await BuildUploadAsync(post, account, video, ct);
        }

        // X is pay-per-use: the estimated cost is taken from the tenant's monthly cap first (a cap of 0 blocks it), and given back if the call did not go through.
        var charge = post.Network == SocialNetworkKeys.X ? options.Value.X.PostCostMicro : 0;
        if (charge > 0 && !await budget.TryReserveAsync(post.Network, charge, ct))
        {
            await audit.RecordAsync(AuditActions.SpendCapBlocked, account.Id, post.Id, "X: the monthly spend cap is not set or is used up", ct);
            return await FailAsync(post, account, new NetworkError(NetworkErrorKind.Rejected,
                "Posting to X is blocked: the monthly spend cap is not set or is used up (Social:X:MonthlySpendCapUsd). Raise it to post."), false, ct);
        }

        var outcome = await provider.PublishAsync(new PublishRequest(token, account.ExternalId, post.Text, post.LinkUrl, post.ImageUrl, post.Culture, upload), ct);
        await credentials.SaveRotatedAsync(account, ct); // X rotates its refresh token on every use, a failed call included
        if (!outcome.Ok && charge > 0 && outcome.Error!.Kind is NetworkErrorKind.Unavailable or NetworkErrorKind.RateLimited or NetworkErrorKind.Token)
            await budget.RefundAsync(post.Network, charge, ct);
        if (!outcome.Ok) return await FailAsync(post, account, outcome.Error!, scheduled, ct);

        var now = clock.GetUtcNow();
        post.MarkPosted(outcome.Value!.ExternalId, outcome.Value.Url, now);
        if (video is not null) await VideoUploadedAsync(post, account, video, outcome.Value, now, ct);
        await posts.UpdateAsync(post, ct); // also saves the video and the announcement (one save)
        await audit.RecordAsync(AuditActions.PostSent, account.Id, post.Id, $"{post.Network}: story {post.StoryId}", ct);
        if (video is { PrivateUntilAudit: true })
            await audit.RecordAsync(AuditActions.VideoPrivateUntilAudit, account.Id, post.Id, $"video {video.VideoId}: asked {video.Privacy}, YouTube kept it private", ct);
        return PostDto.From(post, account.DisplayName);
    }

    /// <summary>The upload's callbacks: the session address goes into the vault (never into the row), the progress into the row, so a retry resumes.</summary>
    private async Task<VideoPublish> BuildUploadAsync(SocialPost post, SocialAccount account, PostVideo video, CancellationToken ct)
    {
        string? session = null;
        if (video.UploadSessionRef is { } held)
        {
            try { session = await secrets.RevealUploadAsync(post.Id, held, ct); }
            catch (System.Security.Cryptography.CryptographicException) { await ForgetSessionAsync(post, video, video.SessionLost(), ct); }
        }
        return new VideoPublish(video.SourceRef, video.Title, video.Tags, video.Privacy, video.MadeForKids, video.CategoryId, video.Language, session,
            SessionStarted: async (uri, total, token) =>
            {
                var reference = await secrets.StoreUploadAsync(post.Id, uri, token);
                var old = video.SessionStarted(reference, total);
                await videos.UpdateAsync(video, token);
                if (old is not null && old != reference) await secrets.ForgetUploadAsync(post.Id, old, token);
                await audit.RecordAsync(AuditActions.VideoUploadStarted, account.Id, post.Id, $"{total} bytes", token);
            },
            Progress: async (bytes, token) => { video.Progress(bytes); await videos.UpdateAsync(video, token); },
            SessionLost: async token => await ForgetSessionAsync(post, video, video.SessionLost(), token));
    }

    private async Task ForgetSessionAsync(SocialPost post, PostVideo video, string? reference, CancellationToken ct)
    {
        await videos.UpdateAsync(video, ct);
        if (reference is not null) await secrets.ForgetUploadAsync(post.Id, reference, ct);
    }

    private async Task VideoUploadedAsync(SocialPost post, SocialAccount account, PostVideo video, PublishedItem result, DateTimeOffset now, CancellationToken ct)
    {
        var old = video.Uploaded(result.ExternalId, result.ActualPrivacy ?? video.Privacy, now, post.Network == SocialNetworkKeys.YouTube);
        if (old is not null) await secrets.ForgetUploadAsync(post.Id, old, ct);
        // Other modules read the video from this notice (or from GET /videos/embeds): the same record, no token, no session address.
        if (post.Network == SocialNetworkKeys.YouTube) // only a YouTube video has an embed to announce
            events.Publish(VideoEvents.Published, VideoViews.Announcement(post, video, options.Value.YouTube), subject: $"post:{post.Id}");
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
