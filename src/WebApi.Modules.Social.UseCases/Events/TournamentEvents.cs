using System.Text.Json;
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

/// <summary>The Tournament events Social listens to (Tournament's contract, by type).</summary>
public static class TournamentEventTypes
{
    public const string ResultRecorded = "tournament.result-recorded.v1";
    public const string ResultCleared = "tournament.result-cleared.v1";

    public static IReadOnlyList<string> Subscriptions { get; } = [ResultRecorded, ResultCleared];
}

/// <summary>What Social reads of Tournament's <c>MatchResultEvent</c> (its own copy of the record; nothing is shared between modules).</summary>
public sealed record MatchResultData(int TournamentId, int MatchId, int Number, int? HomeTeamId, int? AwayTeamId, int? HomeScore, int? AwayScore,
    int? HomePenalties, int? AwayPenalties, bool ExtraTime = false);

/// <summary>
/// Tournament's result events, applied. <b>Recorded</b>: every enabled rule of the tournament makes a <b>draft</b> that says the final score
/// (never a post: a person sends, edits, schedules or cancels it), once per result, network and account. A corrected result is a new
/// version: it makes a new draft and flags the earlier ones ("the story changed"), deleting nothing on the network. <b>Cleared</b>: every post of
/// the match is flagged and kept. The event has no version, so its time (seconds since 2026) orders it; one that is older than what a post has seen is dropped.
/// </summary>
public sealed class TournamentEventsService(IRepository<SocialRule> rules, IRepository<SocialAccount> accounts, IRepository<SocialPost> posts, SocialNetworks networks,
    IPublishedTournamentSource tournaments, ApprovalSubmitter submitter, AuditTrail audit, IOptions<SocialOptions> options, TimeProvider clock)
{
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The post's "story id": one per match, so the posts of a match are found together.</summary>
    public static string StoryIdOf(int tournamentId, int matchId) => $"match:{tournamentId}:{matchId}";

    /// <summary>The result as a version of the match: a corrected score is another revision; the same result again is the same.</summary>
    public static string RevisionOf(MatchResultData d) =>
        $"{d.HomeScore}-{d.AwayScore}-{d.HomePenalties?.ToString() ?? "x"}-{d.AwayPenalties?.ToString() ?? "x"}-{(d.ExtraTime ? "et" : "rt")}";

    /// <summary>The path of the match's own page on the site (<c>/{culture}/tournaments/{id}/matches/{number}</c>); the tournament's page when the event has no match number.</summary>
    public static string MatchPath(string culture, MatchResultData d) =>
        $"/{culture.ToLowerInvariant()}/tournaments/{d.TournamentId}" + (d.Number > 0 ? $"/matches/{d.Number}" : "");

    /// <summary>The event's order: seconds since 2026-01-01 (fits an int for 60 years).</summary>
    public static int VersionOf(DateTimeOffset occurredAt) => (int)Math.Clamp((occurredAt - Epoch).TotalSeconds, 1, int.MaxValue);

    public async Task<int> RecordedAsync(MatchResultData data, DateTimeOffset occurredAt, CancellationToken ct)
    {
        if (data.HomeScore is not { } home || data.AwayScore is not { } away) return 0; // not a result
        var version = VersionOf(occurredAt);
        var storyId = StoryIdOf(data.TournamentId, data.MatchId);
        var revision = RevisionOf(data);

        // A corrected result: the drafts and scheduled posts of the earlier results are flagged (the same result again flags nothing).
        foreach (var post in await posts.ListAsync(new PostsOfStorySpec(storyId), ct))
        {
            if (post.Revision == revision || !post.NoteStoryEvent(StoryEventKinds.Updated, version, clock.GetUtcNow())) continue;
            await posts.UpdateAsync(post, ct);
        }

        var facts = new MatchFacts(data.TournamentId, data.MatchId);
        var matching = (await rules.ListAsync(new RulesListSpec(enabledOnly: true), ct)).Where(r => r.Matches(facts)).ToList();
        if (matching.Count == 0) return 0;

        var made = 0;
        var read = new Dictionary<string, PublishedTournament?>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in matching)
        {
            var account = await accounts.FirstOrDefaultAsync(new AccountByIdSpec(rule.AccountId), ct);
            if (account is null || !account.CanPublish || SocialNetworkKeys.IsVideo(account.Network) || networks.Get(account.Network) is null) continue;

            var culture = rule.TournamentCulture;
            if (!read.TryGetValue(culture, out var tournament)) read[culture] = tournament = await tournaments.GetAsync(data.TournamentId, culture, ct);
            if (tournament is null)
            {
                await Skip(account, $"tournament {data.TournamentId} is not published", data, rule, ct);
                continue;
            }
            if (data.HomeTeamId is not { } homeId || data.AwayTeamId is not { } awayId
                || !tournament.Teams.TryGetValue(homeId, out var homeName) || !tournament.Teams.TryGetValue(awayId, out var awayName))
            {
                await Skip(account, "the match has no team names", data, rule, ct);
                continue;
            }
            if (networks.Get(account.Network)!.CannotPostReason(null) is { } why)
            {
                await Skip(account, why, data, rule, ct);
                continue;
            }
            var link = StoryLinks.Absolute(options.Value.SiteBaseUrl, MatchPath(culture, data));
            if (link is null) throw new InvalidOperationException("Social:SiteBaseUrl is not set, so a draft cannot be made."); // thrown: the event is delivered again after it is set

            var key = SocialPost.KeyOf(storyId, revision, account.Network, account.Id);
            if (await posts.AnyAsync(new PostByKeySpec(key), ct)) continue; // this result is already there (a repeat, or another rule)

            var score = ScoreText.Score(home, away, data.HomePenalties, data.AwayPenalties, data.ExtraTime, culture);
            var text = ScoreText.Render(rule.TextTemplate, homeName, awayName, score);
            var draft = SocialPost.Draft(storyId, revision, culture.ToLowerInvariant(), account.Network, account.Id, text,
                StoryLinks.Tagged(link, account.Network, options.Value), null, rule.Id, version, clock.GetUtcNow(), rule.RequiresApproval, rule.AuthorMayApprove);
            if (rule.RequiresApproval && draft.Scopes.Count > 0) submitter.Submit(draft, null);
            try { await posts.AddAsync(draft, ct); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                if (await posts.AnyAsync(new PostByKeySpec(key), ct)) continue; // lost a race to another replica
                throw;
            }
            await audit.RecordAsync(AuditActions.PostDrafted, account.Id, draft.Id, $"{account.Network}: match {data.TournamentId}/{data.MatchId} by rule '{rule.Name}'", ct);
            made++;
        }
        return made;
    }

    /// <summary>A result taken back: every post of the match is flagged (a scheduled one is held back as a draft) and kept, never deleted on the network.</summary>
    public async Task<int> ClearedAsync(MatchResultData data, DateTimeOffset occurredAt, CancellationToken ct)
    {
        var version = VersionOf(occurredAt);
        var changed = 0;
        foreach (var post in await posts.ListAsync(new PostsOfStorySpec(StoryIdOf(data.TournamentId, data.MatchId)), ct))
        {
            if (!post.NoteStoryEvent(StoryEventKinds.Unpublished, version, clock.GetUtcNow())) continue;
            await posts.UpdateAsync(post, ct);
            await audit.RecordAsync(AuditActions.PostStoryUnpublished, post.AccountId, post.Id, $"{post.Network}: match {data.TournamentId}/{data.MatchId} had its result taken back; the post is kept", ct);
            changed++;
        }
        return changed;
    }

    private Task Skip(SocialAccount account, string why, MatchResultData data, SocialRule rule, CancellationToken ct) =>
        audit.RecordAsync(AuditActions.RuleSkipped, account.Id, null, $"{account.Network}: match {data.TournamentId}/{data.MatchId} by rule '{rule.Name}': {why}", ct);
}

/// <summary>The two Tournament events, one handler (registered once per type). A failure is thrown: the platform delivers the event again.</summary>
public sealed class TournamentEventHandler(TournamentEventsService service) : IIntegrationEventHandler
{
    public async Task HandleAsync(IntegrationEnvelope envelope, CancellationToken ct)
    {
        var data = envelope.Data.Deserialize<MatchResultData>(IntegrationEnvelope.JsonOptions);
        if (data is null) return;
        switch (envelope.Type)
        {
            case TournamentEventTypes.ResultRecorded: await service.RecordedAsync(data, envelope.OccurredAt, ct); break;
            case TournamentEventTypes.ResultCleared: await service.ClearedAsync(data, envelope.OccurredAt, ct); break;
        }
    }
}
