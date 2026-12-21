using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Posts;

/// <summary>What a person needs before acting on a stored post: the post, its account, the right to post there, a story still up.</summary>
public sealed class DraftGuard(IRepository<SocialPost> posts, IRepository<SocialAccount> accounts, SocialNetworks networks, IAccessScopes access)
{
    public sealed record Loaded(SocialPost Post, SocialAccount Account, ISocialNetwork Provider, string Me);

    public async Task<Result<Loaded>> LoadAsync(Guid id, bool forSending, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<Loaded>.Unauthorized("Sign in first.");
        var post = await posts.FirstOrDefaultAsync(new PostByIdSpec(id), ct);
        if (post is null) return Result<Loaded>.NotFound("No such post.");
        var account = await accounts.FirstOrDefaultAsync(new AccountByIdSpec(post.AccountId), ct);
        if (account is null) return Result<Loaded>.NotFound("The account of this post is gone.");
        if (!account.MayPost(me)) return Result<Loaded>.Forbidden("You may not post to this account.");
        var provider = networks.Get(post.Network);
        if (forSending)
        {
            if (post.UnpublishedAt is not null) return Result<Loaded>.Conflict("The story was taken down after this post was made, so it cannot be sent. Cancel it.");
            if (!post.Sendable) return Result<Loaded>.Conflict("This post needs an approver's approval first.");
            if (!account.CanPublish) return Result<Loaded>.Conflict("This account is not connected: connect it again first.");
            if (provider is null) return Result<Loaded>.Conflict($"The network '{post.Network}' is not available.");
        }
        return new Loaded(post, account, provider!, me);
    }

    public Result? CheckLength(ISocialNetwork provider, SocialPost post, string text) =>
        provider.Measure(text, post.LinkUrl) is var used && used > provider.Limit(post.ImageUrl is not null)
            ? Result.Invalid(new ValidationError($"The text is too long for {post.Network}: {used} of {provider.Limit(post.ImageUrl is not null)} characters. Shorten it."))
            : null;
}

/// <summary>Sends a draft (or a scheduled, failed or cancelled post) now, with its text as it is or as edited.</summary>
public sealed record SendPostCommand(Guid Id, string? Text = null) : ICommand<Result<PostDto>>;

public sealed class SendPostHandler(DraftGuard guard, PostSender sender, IAccessScopes access) : ICommandHandler<SendPostCommand, Result<PostDto>>
{
    public async ValueTask<Result<PostDto>> Handle(SendPostCommand command, CancellationToken ct)
    {
        var loaded = await guard.LoadAsync(command.Id, forSending: true, ct);
        if (!loaded.IsSuccess) return loaded.As<PostDto>();
        var (post, account, provider, me) = loaded.Value;
        if (post.State is SocialPostState.Posted or SocialPostState.Deleted) return PostDto.From(post, account.DisplayName, alreadySent: true);
        if (post.State == SocialPostState.Posting) return Result<PostDto>.Conflict("This post is being sent right now.");

        var text = string.IsNullOrWhiteSpace(command.Text) ? post.Text : command.Text.Trim();
        if (guard.CheckLength(provider, post, text) is { } tooLong) return tooLong.As<PostDto>();
        post.Retry(text, post.LinkUrl, post.ImageUrl, me, access.ActorId);
        return await sender.SendAsync(post, account, provider, ct);
    }
}

/// <summary>Sends it later, at a time a person chose; the scheduler sends it when it is due (and takes the post under a lease).</summary>
public sealed record SchedulePostCommand(Guid Id, DateTimeOffset DueAt, string? Text = null) : ICommand<Result<PostDto>>;

public sealed class SchedulePostHandler(DraftGuard guard, IRepository<SocialPost> posts, AuditTrail audit, IAccessScopes access, TimeProvider clock)
    : ICommandHandler<SchedulePostCommand, Result<PostDto>>
{
    public async ValueTask<Result<PostDto>> Handle(SchedulePostCommand command, CancellationToken ct)
    {
        var loaded = await guard.LoadAsync(command.Id, forSending: true, ct);
        if (!loaded.IsSuccess) return loaded.As<PostDto>();
        var (post, account, provider, me) = loaded.Value;
        if (post.State is not (SocialPostState.Draft or SocialPostState.Approved or SocialPostState.Scheduled or SocialPostState.Failed or SocialPostState.Cancelled))
            return Result<PostDto>.Conflict("Only a draft, approved, scheduled, failed or cancelled post can be scheduled.");
        if (command.DueAt <= clock.GetUtcNow().AddSeconds(-30)) return Result<PostDto>.Invalid(new ValidationError("The time is in the past."));

        if (!string.IsNullOrWhiteSpace(command.Text))
        {
            var text = command.Text.Trim();
            if (guard.CheckLength(provider, post, text) is { } tooLong) return tooLong.As<PostDto>();
            post.Edit(text);
        }
        post.Schedule(command.DueAt, me, access.ActorId);
        await posts.UpdateAsync(post, ct);
        await audit.RecordAsync(AuditActions.PostScheduled, account.Id, post.Id, $"{post.Network}: story {post.StoryId} at {command.DueAt:u}", ct);
        return PostDto.From(post, account.DisplayName);
    }
}

/// <summary>Stops a draft, a scheduled or a failed post: it stays in the history and is not sent.</summary>
public sealed record CancelPostCommand(Guid Id) : ICommand<Result<PostDto>>;

public sealed class CancelPostHandler(DraftGuard guard, IRepository<SocialPost> posts, AuditTrail audit) : ICommandHandler<CancelPostCommand, Result<PostDto>>
{
    public async ValueTask<Result<PostDto>> Handle(CancelPostCommand command, CancellationToken ct)
    {
        var loaded = await guard.LoadAsync(command.Id, forSending: false, ct);
        if (!loaded.IsSuccess) return loaded.As<PostDto>();
        var (post, account, _, _) = loaded.Value;
        if (post.State is not (SocialPostState.Draft or SocialPostState.Scheduled or SocialPostState.Failed or SocialPostState.PendingApproval or SocialPostState.Approved))
            return Result<PostDto>.Conflict("Only a draft, scheduled, failed or approved post, or one waiting for approval, can be cancelled.");
        post.Cancel();
        await posts.UpdateAsync(post, ct);
        await audit.RecordAsync(AuditActions.PostCancelled, account.Id, post.Id, $"{post.Network}: story {post.StoryId}", ct);
        return PostDto.From(post, account.DisplayName);
    }
}
