using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Rules;
using soft.square.net.WebApi.Modules.Social.Core.Text;
using soft.square.net.WebApi.Modules.Social.UseCases.Approval;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;
using soft.square.net.WebApi.Modules.Social.UseCases.Posts;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Events;

/// <summary>The Content events Social listens to (Content's contract, by type; the manifest's Subscriptions).</summary>
public static class SocialEvents
{
    public const string PostPublished = "content.post-published.v1";
    public const string PostUpdated = "content.post-updated.v1";
    public const string PostUnpublished = "content.post-unpublished.v1";

    /// <summary>The Content events only (<see cref="StoryEventHandler"/>).</summary>
    public static IReadOnlyList<string> ContentTypes { get; } = [PostPublished, PostUpdated, PostUnpublished];

    /// <summary>Every event the module listens to: Content's and Tournament's (the manifest's Subscriptions).</summary>
    public static IReadOnlyList<string> Subscriptions { get; } = [PostPublished, PostUpdated, PostUnpublished, .. TournamentEventTypes.Subscriptions];
}

/// <summary>What Social reads of Content's <c>PostPublication</c> / <c>PostUnpublished</c> data (its own copy of the record).</summary>
public sealed record StoryEventData(string? PublicId, int Version, string? PostKind, IReadOnlyList<string>? Categories, string? UnitPath, IReadOnlyList<string>? Languages, Guid? UnitId = null);

/// <summary>
/// Content's story events, applied. <b>Published</b>: every enabled rule that matches makes a <b>draft</b> for its account (never a
/// post: a person sends, edits, schedules or cancels it), once per story version, network and account, so a repeated event or two
/// rules for one account make one draft. <b>Updated</b>: unsent drafts and scheduled posts of the story are flagged to be checked.
/// <b>Unpublished</b>: every post of the story is flagged and kept, never deleted on the network; a scheduled one is held back as a draft.
/// A version older than one already applied to a post is dropped (the version only grows).
/// </summary>
public sealed class StoryEventsService(IRepository<SocialRule> rules, IRepository<SocialAccount> accounts, IRepository<SocialPost> posts, SocialNetworks networks,
    IPublishedStorySource stories, ApprovalSubmitter submitter, AuditTrail audit, IOptions<SocialOptions> options, TimeProvider clock, ILogger<StoryEventsService> log, Stats.CommentPurger purger)
{
    public async Task<int> PublishedAsync(StoryEventData data, CancellationToken ct)
    {
        if (data.PublicId is not { Length: > 0 } storyId) return 0;
        var facts = new StoryFacts(storyId, data.Languages ?? [], data.Categories ?? [], data.UnitPath, data.PostKind);
        var matching = (await rules.ListAsync(new RulesListSpec(enabledOnly: true), ct)).Where(r => r.Matches(facts)).ToList();
        if (matching.Count == 0) return 0;
        // The event lists the translations only, so the story's own language is read from Content and put first.
        if (await stories.GetAsync(storyId, null, ct) is not { } own) return 0; // not live (any more): nothing to post
        facts = facts with { Languages = [own.OriginalLanguage, .. facts.Languages] };

        var made = 0;
        foreach (var rule in matching)
        {
            if (rule.PickCulture(facts.Languages) is not { } culture) continue;
            var account = await accounts.FirstOrDefaultAsync(new AccountByIdSpec(rule.AccountId), ct);
            if (account is null || !account.CanPublish || SocialNetworkKeys.IsVideo(account.Network) || networks.Get(account.Network) is null)
            {
                log.LogInformation("Rule {Rule} skipped: its account is not connected", rule.Id);
                continue;
            }

            var story = await stories.GetAsync(storyId, culture, ct);
            if (story is null) continue; // not live (any more): nothing to post
            if (networks.Get(account.Network)!.CannotPostReason(story.ImageUrl) is { } why)
            {
                // e.g. Instagram needs an image: no draft is made that could only fail at send time, and the editors can see why.
                await audit.RecordAsync(AuditActions.RuleSkipped, account.Id, null, $"{account.Network}: story {story.PublicId} by rule '{rule.Name}': {why}", ct);
                continue;
            }
            var link = StoryLinks.Absolute(options.Value.SiteBaseUrl, story.Path);
            if (link is null) throw new InvalidOperationException("Social:SiteBaseUrl is not set, so a draft cannot be made."); // thrown: the event is delivered again after it is set

            var key = SocialPost.KeyOf(story.PublicId, story.Revision, account.Network, account.Id);
            if (await posts.AnyAsync(new PostByKeySpec(key), ct)) continue; // this version is already there (a repeat, or another rule)

            var text = RenderTemplate(rule.TextTemplate, story.Title);
            var draft = SocialPost.Draft(story.PublicId, story.Revision, story.Culture, account.Network, account.Id, text,
                StoryLinks.Tagged(link, account.Network, options.Value), story.ImageUrl, rule.Id, data.Version, clock.GetUtcNow(),
                rule.RequiresApproval, rule.AuthorMayApprove, data.UnitId);
            // Needs approval: the draft is born waiting, and the workflow is told in the same save.
            if (rule.RequiresApproval && draft.Scopes.Count > 0) submitter.Submit(draft, null);
            try { await posts.AddAsync(draft, ct); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                if (await posts.AnyAsync(new PostByKeySpec(key), ct)) continue; // lost a race to another replica: that one made it
                throw;
            }
            await audit.RecordAsync(AuditActions.PostDrafted, account.Id, draft.Id, $"{account.Network}: story {story.PublicId} by rule '{rule.Name}'", ct);
            made++;
        }
        return made;
    }

    public async Task<int> ChangedAsync(string kind, StoryEventData data, CancellationToken ct)
    {
        if (data.PublicId is not { Length: > 0 } storyId) return 0;
        var changed = 0;
        foreach (var post in await posts.ListAsync(new PostsOfStorySpec(storyId), ct))
        {
            if (!post.NoteStoryEvent(kind, data.Version, clock.GetUtcNow())) continue;
            await posts.UpdateAsync(post, ct);
            if (kind == StoryEventKinds.Unpublished)
            {
                await audit.RecordAsync(AuditActions.PostStoryUnpublished, post.AccountId, post.Id, $"{post.Network}: story {storyId} was taken down; the post is kept", ct);
                if (options.Value.Stats.PurgeCommentsOnUnpublish)
                    await purger.PurgeAsync(post, "the story was unpublished", stopReading: false, ct);
            }
            changed++;
        }
        return changed;
    }

    /// <summary>The template with <c>{title}</c> replaced by the title as a right-to-left-safe teaser text.</summary>
    public static string RenderTemplate(string template, string title) =>
        template.Replace("{title}", TeaserText.FromTitle(title), StringComparison.Ordinal).Trim();
}

/// <summary>The three Content events, one handler (registered once per type). A failure is thrown: the platform delivers the event again.</summary>
public sealed class StoryEventHandler(StoryEventsService service) : IIntegrationEventHandler
{
    public async Task HandleAsync(IntegrationEnvelope envelope, CancellationToken ct)
    {
        var data = envelope.Data.Deserialize<StoryEventData>(IntegrationEnvelope.JsonOptions);
        if (data is null) return;
        switch (envelope.Type)
        {
            case SocialEvents.PostPublished: await service.PublishedAsync(data, ct); break;
            case SocialEvents.PostUpdated: await service.ChangedAsync(StoryEventKinds.Updated, data, ct); break;
            case SocialEvents.PostUnpublished: await service.ChangedAsync(StoryEventKinds.Unpublished, data, ct); break;
        }
    }
}
