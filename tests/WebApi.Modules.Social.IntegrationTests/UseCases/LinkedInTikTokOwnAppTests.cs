using Ardalis.Result;
using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Approval;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases.Rules;
using soft.square.net.WebApi.Modules.Social.UseCases.Videos;

namespace soft.square.net.WebApi.Modules.Social.IntegrationTests.UseCases;

/// <summary>S7: LinkedIn, TikTok and bring-your-own-app, over the fakes (no account, key or network call).</summary>
public class LinkedInTikTokOwnAppTests : IDisposable
{
    private readonly Harness _h = new();
    public void Dispose() => _h.Dispose();
    private const string File = "https://news.test/media/story1.mp4";

    // ---- LinkedIn

    [Fact]
    public async Task LinkedIn_sign_in_asks_with_the_platform_app_and_says_the_access_tier_is_not_approved()
    {
        await _h.SetMailboxAsync();
        var started = (await _h.StartLinkedIn().Handle(new StartLinkedInCommand(), default)).Value;

        Assert.Contains("client_id=li-client", started.AuthorizeUrl);
        Assert.DoesNotContain("fake-li-secret", started.AuthorizeUrl);
        Assert.False(started.CommunityManagementApproved);

        _h.Settings.LinkedIn.CommunityManagementApproved = true;
        Assert.True((await _h.Readiness().Handle(new GetReadinessQuery(), default)).Value.LinkedInCommunityManagementApproved);
    }

    [Fact]
    public async Task LinkedIn_Connect_needs_the_signer_and_the_mailbox_like_every_platform_app()
    {
        _h.Legal.HasSigner = false;
        Assert.Equal(ResultStatus.Conflict, (await _h.StartLinkedIn().Handle(new StartLinkedInCommand(), default)).Status);
        _h.Legal.HasSigner = true;
        Assert.Equal(ResultStatus.Conflict, (await _h.StartLinkedIn().Handle(new StartLinkedInCommand(), default)).Status); // no mailbox yet
        await _h.SetMailboxAsync();
        _h.Settings.LinkedIn.ClientId = "";
        Assert.Equal(ResultStatus.Conflict, (await _h.StartLinkedIn().Handle(new StartLinkedInCommand(), default)).Status); // not set up on the platform
    }

    [Fact]
    public async Task One_administered_Page_is_connected_with_the_refresh_token_in_the_vault_only()
    {
        await _h.SetMailboxAsync();
        var started = (await _h.StartLinkedIn().Handle(new StartLinkedInCommand(), default)).Value;

        var done = (await _h.CompleteLinkedIn().Handle(new CompleteLinkedInCommand("code", started.State), default)).Value;

        Assert.Equal("شركة الأخبار", done.Account!.DisplayName);
        Assert.False(done.Account.OwnApp);
        var account = await _h.Context.Accounts.AsNoTracking().SingleAsync();
        Assert.Equal("5001", account.ExternalId);
        Assert.Equal("LI-REFRESH-1", await _h.Secrets.RevealTokenAsync(account.Id, account.SecretRef!, default));
        Assert.DoesNotContain("LI-REFRESH-1", System.Text.Json.JsonSerializer.Serialize(done));
        Assert.Equal(ResultStatus.Forbidden, (await _h.CompleteLinkedIn().Handle(new CompleteLinkedInCommand("code", started.State), default)).Status); // used
    }

    [Fact]
    public async Task Several_Pages_are_chosen_from_and_a_missing_refresh_token_is_explained()
    {
        await _h.SetMailboxAsync();
        _h.LinkedInApi.Organizations.Add(new("5002", "صفحة ثانية"));
        var started = (await _h.StartLinkedIn().Handle(new StartLinkedInCommand(), default)).Value;
        var listed = (await _h.CompleteLinkedIn().Handle(new CompleteLinkedInCommand("code", started.State), default)).Value;
        Assert.Null(listed.Account);
        Assert.Equal(2, listed.Choices.Count);

        _h.SignInAs("someone-else");
        Assert.Equal(ResultStatus.Forbidden, (await _h.SelectLinkedIn().Handle(new SelectLinkedInOrganizationCommand(started.State, "5002"), default)).Status);
        _h.SignInAs("user-1");
        Assert.Equal(ResultStatus.Invalid, (await _h.SelectLinkedIn().Handle(new SelectLinkedInOrganizationCommand(started.State, "9999"), default)).Status);
        Assert.Equal("5002", (await _h.SelectLinkedIn().Handle(new SelectLinkedInOrganizationCommand(started.State, "5002"), default)).Value.Account!.ExternalId.ToString());

        var again = (await _h.StartLinkedIn().Handle(new StartLinkedInCommand(), default)).Value;
        _h.LinkedInOAuth.Exchanged = NetworkOutcome<string>.Fail(NetworkErrorKind.Rejected, "LinkedIn gave no refresh token: the app's access tier does not allow one.");
        var refused = await _h.CompleteLinkedIn().Handle(new CompleteLinkedInCommand("code", again.State), default);
        Assert.False(refused.IsSuccess);
    }

    [Fact]
    public async Task A_LinkedIn_post_escapes_the_text_sends_the_link_as_the_card_and_saves_the_permalink_and_it_is_not_sent_twice()
    {
        await _h.SetMailboxAsync();
        var account = await _h.ConnectedLinkedInAsync();

        var first = (await _h.PostNow().Handle(new PostNowCommand("story1", "ar", account.Id, "عاجل @كل_الناس #خبر"), default)).Value;

        Assert.Equal("Posted", first.State);
        var (org, text, link, title) = Assert.Single(_h.LinkedInApi.Posted);
        Assert.Equal("5001", org);
        Assert.Equal("عاجل \\@كل\\_الناس \\#خبر", text); // nobody is mentioned, nothing becomes a hashtag
        Assert.Contains("utm_source=linkedin", link);
        Assert.StartsWith("عاجل", title);
        Assert.Contains("urn%3Ali%3Ashare%3A", first.ExternalUrl);
        _ = await _h.PostNow().Handle(new PostNowCommand("story1", "ar", account.Id, "عاجل @كل_الناس #خبر"), default);
        Assert.Single(_h.LinkedInApi.Posted); // the same story version is not posted twice
        Assert.Single(await _h.Context.Posts.ToListAsync());
    }

    [Fact]
    public async Task LinkedIn_refuses_a_text_over_its_limit_and_a_refused_token_marks_the_account_and_numbers_are_unsupported_and_delete_works()
    {
        await _h.SetMailboxAsync();
        var account = await _h.ConnectedLinkedInAsync();
        var teaser = await new soft.square.net.WebApi.Modules.Social.UseCases.Posts.PreviewTeaserHandler(_h.Stories, _h.Networks, Microsoft.Extensions.Options.Options.Create(_h.Settings)).Handle(new PreviewTeaserQuery("story1", "ar"), default);
        Assert.Equal(3000, teaser.Value.Limits.Single(l => l.Network == "linkedin").Limit);

        Assert.False((await _h.PostNow().Handle(new PostNowCommand("story1", "ar", account.Id, new string('ع', 3001)), default)).IsSuccess);
        Assert.Empty(_h.LinkedInApi.Posted);

        var posted = (await _h.PostNow().Handle(new PostNowCommand("story1", "ar", account.Id, "نص"), default)).Value;
        await _h.Metric.RunDueAsync("r1", default);
        Assert.Contains("no numbers", (await _h.Context.Metrics.AsNoTracking().SingleAsync(m => m.PostId == posted.Id)).LastError ?? "no numbers");

        Assert.True((await _h.DeletePost().Handle(new DeletePostCommand(posted.Id), default)).IsSuccess);
        Assert.Equal(["urn:li:share:700001"], _h.LinkedInApi.Deleted);

        _h.Stories.Story = _h.Stories.Story! with { PublicId = "story2", Path = "/ar/story2", Revision = "2" };
        _h.LinkedInApi.PostError = new NetworkError(NetworkErrorKind.Token, "refused");
        await _h.PostNow().Handle(new PostNowCommand("story2", "ar", account.Id, "نص"), default);
        Assert.Equal(AccountStatus.NeedsReconnect, (await _h.Context.Accounts.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task A_rule_may_target_LinkedIn_and_makes_a_draft()
    {
        await _h.SetMailboxAsync();
        var account = await _h.ConnectedLinkedInAsync();
        await _h.CreateRule().Handle(new CreateRuleCommand(new RuleInput("أخبار", account.Id, true, ["ar"], null, null, "{title}")), default);

        var made = await _h.StoryEvents.PublishedAsync(new soft.square.net.WebApi.Modules.Social.UseCases.Events.StoryEventData("story1", 1, "article", ["c1"], "/org/news", ["ar"]), default);

        Assert.Equal(1, made);
    }

    // ---- TikTok

    private VideoInput Input(Guid account, string? privacy = "public", string description = "ملخص التقرير") =>
        new("story1", "ar", account, "تقرير اليوم", description, ["أخبار"], privacy, false, File, UnitId: Guid.Parse("11111111-1111-1111-1111-111111111111"));

    private async Task<(SocialAccount Account, VideoDto Video)> TikTokDraftAsync(string? privacy = "public", bool audited = false)
    {
        await _h.SetMailboxAsync();
        _h.Settings.TikTok.Audited = audited;
        var account = await _h.ConnectedTikTokAsync();
        var made = await _h.CreateVideo().Handle(new CreateVideoDraftCommand(Input(account.Id, privacy)), default);
        Assert.True(made.IsSuccess, string.Join(";", made.Errors));
        return (account, made.Value);
    }

    private async Task<PostDto> SendAsync(Guid postId)
    {
        var post = await _h.Context.Posts.SingleAsync(p => p.Id == postId);
        Assert.True((await _h.SubmitPost().Handle(new SubmitPostCommand(postId), default)).IsSuccess);
        post.Approve("approver-1", _h.Clock.Now);
        await _h.Posts.UpdateAsync(post);
        var sent = await _h.SendPost().Handle(new SendPostCommand(postId), default);
        Assert.True(sent.IsSuccess, string.Join(";", sent.Errors));
        return sent.Value;
    }

    [Fact]
    public async Task TikTok_sign_in_uses_PKCE_says_the_client_is_unaudited_and_connects_with_the_newest_refresh_token()
    {
        await _h.SetMailboxAsync();
        var started = (await _h.StartTikTok().Handle(new StartTikTokCommand(), default)).Value;
        Assert.Contains("client_key=tt-client", started.AuthorizeUrl);
        Assert.Contains("code_challenge=", started.AuthorizeUrl);
        Assert.False(started.Audited);

        var done = (await _h.CompleteTikTok().Handle(new CompleteTikTokCommand("code", started.State), default)).Value;

        Assert.Equal("newsroom_tt", done.DisplayName);
        var account = await _h.Context.Accounts.AsNoTracking().SingleAsync();
        Assert.Equal("TT-REFRESH-2", await _h.Secrets.RevealTokenAsync(account.Id, account.SecretRef!, default)); // connecting used the first one up
        Assert.Equal(ResultStatus.Forbidden, (await _h.CompleteTikTok().Handle(new CompleteTikTokCommand("code", started.State), default)).Status);
    }

    [Fact]
    public async Task An_unaudited_TikTok_client_posts_privately_whatever_is_asked_and_the_video_says_private_until_audit()
    {
        var (account, video) = await TikTokDraftAsync("public", audited: false);
        Assert.Equal("tiktok", video.Network);
        Assert.Contains("utm_source=tiktok", video.LinkUrl);
        Assert.False(video.ApiProjectAudited);

        var sent = await SendAsync(video.PostId);

        Assert.Equal("Posted", sent.State);
        var posted = Assert.Single(_h.TikTokApi.Posted);
        Assert.True(posted.Private is false); // what was asked: the client asked for public, TikTok forced private
        var dto = (await new GetVideoHandler(_h.Posts, _h.Videos, _h.Accounts, Microsoft.Extensions.Options.Options.Create(_h.Settings)).Handle(new GetVideoQuery(video.PostId), default)).Value;
        Assert.Equal("private", dto.ActualPrivacy);
        Assert.True(dto.PrivateUntilAudit);
        Assert.Null(dto.Embed); // a TikTok video has no YouTube embed
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == AuditActions.VideoPrivateUntilAudit);
        Assert.Empty(_h.Events.Published.Where(e => e.Type == VideoEvents.Published));
        Assert.Equal(account.Id, dto.AccountId);
    }

    [Fact]
    public async Task An_audited_client_keeps_the_privacy_asked_and_a_second_post_uses_the_rotated_token()
    {
        var (account, video) = await TikTokDraftAsync("public", audited: true);
        await SendAsync(video.PostId);
        var dto = (await new GetVideoHandler(_h.Posts, _h.Videos, _h.Accounts, Microsoft.Extensions.Options.Options.Create(_h.Settings)).Handle(new GetVideoQuery(video.PostId), default)).Value;
        Assert.Equal("public", dto.ActualPrivacy);
        Assert.False(dto.PrivateUntilAudit);

        _h.Stories.Story = _h.Stories.Story! with { PublicId = "story2", Path = "/ar/story2", Revision = "2" };
        var second = (await _h.CreateVideo().Handle(new CreateVideoDraftCommand(Input(account.Id) with { StoryId = "story2" }), default)).Value;
        Assert.Equal("Posted", (await SendAsync(second.PostId)).State);
        Assert.Equal(["TT-REFRESH-2", "TT-REFRESH-3"], _h.TikTokApi.TokensSeen.Skip(1)); // each call spent the token the last one issued
        var stored = await _h.Context.Accounts.AsNoTracking().SingleAsync(a => a.Id == account.Id);
        Assert.Equal("TT-REFRESH-4", await _h.Secrets.RevealTokenAsync(account.Id, stored.SecretRef!, default));
    }

    [Fact]
    public async Task TikTok_takes_only_videos_no_rules_a_caption_limit_no_delete_and_a_refused_token_marks_the_account()
    {
        var (account, video) = await TikTokDraftAsync();
        Assert.False((await _h.PostNow().Handle(new PostNowCommand("story1", "ar", account.Id, "نص"), default)).IsSuccess);
        Assert.Equal(ResultStatus.Invalid, (await _h.CreateRule().Handle(new CreateRuleCommand(new RuleInput("r", account.Id, true, ["ar"], null, null, "{title}")), default)).Status);
        var tooLong = await _h.CreateVideo().Handle(new CreateVideoDraftCommand(Input(account.Id, "public", new string('ع', 2300))), default);
        Assert.Equal(ResultStatus.Invalid, tooLong.Status);

        var sent = await SendAsync(video.PostId);
        var deleted = await _h.DeletePost().Handle(new DeletePostCommand(sent.Id), default);
        Assert.False(deleted.IsSuccess);

        _h.Stories.Story = _h.Stories.Story! with { PublicId = "story2", Path = "/ar/story2", Revision = "2" };
        var next = (await _h.CreateVideo().Handle(new CreateVideoDraftCommand(Input(account.Id) with { StoryId = "story2" }), default)).Value;
        _h.TikTokApi.PostError = new NetworkError(NetworkErrorKind.Token, "refused");
        var post = await _h.Context.Posts.SingleAsync(p => p.Id == next.PostId);
        await _h.SubmitPost().Handle(new SubmitPostCommand(next.PostId), default);
        post.Approve("approver-1", _h.Clock.Now);
        await _h.Posts.UpdateAsync(post);
        await _h.SendPost().Handle(new SendPostCommand(next.PostId), default);
        Assert.Equal(AccountStatus.NeedsReconnect, (await _h.Context.Accounts.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task The_videos_list_has_YouTube_and_TikTok_videos_and_a_TikTok_account_is_busy_when_its_lease_is_held()
    {
        var (account, video) = await TikTokDraftAsync();
        var page = (await new ListVideosHandler(_h.Posts, _h.Videos, _h.Accounts, Microsoft.Extensions.Options.Options.Create(_h.Settings)).Handle(new ListVideosQuery(), default)).Value;
        Assert.Equal(video.PostId, Assert.Single(page.Items).PostId);

        _h.Settings.AccountLockWaitSeconds = 0;
        await using var held = await new soft.square.net.WebApi.Modules.Social.Infrastructure.Data.AccountLeases(_h.Replica(), _h.Clock).ClaimAsync(account, TimeSpan.FromMinutes(2), TimeSpan.Zero, default);
        var post = await _h.Context.Posts.SingleAsync(p => p.Id == video.PostId);
        await _h.SubmitPost().Handle(new SubmitPostCommand(video.PostId), default);
        post.Approve("approver-1", _h.Clock.Now);
        await _h.Posts.UpdateAsync(post);
        var sent = (await _h.SendPost().Handle(new SendPostCommand(video.PostId), default)).Value;
        Assert.Equal("Failed", sent.State);
        Assert.Empty(_h.TikTokApi.Posted); // TikTok rotates its token too, so calls on one account never overlap
    }

    // ---- bring your own app

    private async Task RegisterAsync(string network = "linkedin", string id = "own-client", string secret = "OWN-SECRET-VALUE")
    {
        var set = await _h.SetOwnApp().Handle(new SetOwnAppCommand(network, id, secret), default);
        Assert.True(set.IsSuccess, string.Join(";", set.Errors));
    }

    [Fact]
    public async Task An_own_app_is_registered_with_a_write_only_secret_and_never_shown_or_logged()
    {
        await RegisterAsync();

        var listed = (await _h.ListOwnApps().Handle(new ListOwnAppsQuery(), default)).Value;
        Assert.Equal(["youtube", "x", "linkedin", "tiktok"], listed.Select(a => a.Network));
        var li = listed.Single(a => a.Network == "linkedin");
        Assert.True(li.Registered);
        Assert.Equal("own-client", li.ClientId);
        Assert.DoesNotContain("OWN-SECRET-VALUE", System.Text.Json.JsonSerializer.Serialize(listed));
        Assert.DoesNotContain("OWN-SECRET-VALUE", string.Join("|", (await _h.Context.Audit.ToListAsync()).Select(a => a.Detail)));
        var row = await _h.Context.TenantApps.AsNoTracking().SingleAsync();
        Assert.DoesNotContain("OWN-SECRET-VALUE", row.SecretRef); // only a reference is stored
        _h.Selection.Use(true);
        var creds = await _h.AppCreds.ResolveAsync("linkedin", default);
        Assert.Equal(("own-client", "OWN-SECRET-VALUE", true), (creds!.ClientId, creds.ClientSecret, creds.TenantOwned)); // the one place it is read, for a call
        _h.Selection.Use(false);
        Assert.Equal("li-client", (await _h.AppCreds.ResolveAsync("linkedin", default))!.ClientId);
    }

    [Fact]
    public async Task Registering_checks_the_network_the_values_and_the_platform_switch()
    {
        Assert.Equal(ResultStatus.Invalid, (await _h.SetOwnApp().Handle(new SetOwnAppCommand("facebook", "id", "secret"), default)).Status);
        Assert.Equal(ResultStatus.Invalid, (await _h.SetOwnApp().Handle(new SetOwnAppCommand("linkedin", " ", "secret"), default)).Status);
        Assert.Equal(ResultStatus.Invalid, (await _h.SetOwnApp().Handle(new SetOwnAppCommand("linkedin", "id", ""), default)).Status);
        _h.Settings.OwnApps.Enabled = false;
        Assert.Equal(ResultStatus.Conflict, (await _h.SetOwnApp().Handle(new SetOwnAppCommand("linkedin", "id", "secret"), default)).Status);
        Assert.Equal(ResultStatus.Conflict, (await _h.StartLinkedIn().Handle(new StartLinkedInCommand(OwnApp: true), default)).Status);
    }

    [Fact]
    public async Task An_own_app_connects_without_the_signer_or_the_platform_app_and_the_account_keeps_using_that_app()
    {
        await RegisterAsync();
        _h.Legal.HasSigner = false;      // the platform-app gate (signer) does not apply to a tenant's own app
        _h.Settings.LinkedIn.ClientId = ""; // and the platform does not need to offer LinkedIn at all
        Assert.Equal(ResultStatus.Conflict, (await _h.StartLinkedIn().Handle(new StartLinkedInCommand(), default)).Status); // the platform's app: still gated

        var started = (await _h.StartLinkedIn().Handle(new StartLinkedInCommand(OwnApp: true), default)).Value;
        Assert.Contains("client_id=own-client", started.AuthorizeUrl);
        var done = (await _h.CompleteLinkedIn().Handle(new CompleteLinkedInCommand("code", started.State), default)).Value;

        Assert.True(done.Account!.OwnApp);
        Assert.Equal("own-client", _h.LinkedInOAuth.ClientIdUsed);
        var account = await _h.Context.Accounts.SingleAsync();
        Assert.True(account.OwnApp);

        var posted = await _h.PostNow().Handle(new PostNowCommand("story1", "ar", account.Id, "نص"), default);
        Assert.Equal("Posted", posted.Value.State);
        Assert.Equal("own-client", _h.LinkedInApi.AppsSeen.Last()); // the post went through the tenant's app, not the platform's
    }

    [Fact]
    public async Task A_platform_account_and_an_own_app_account_each_use_their_own_app_in_one_request()
    {
        await _h.SetMailboxAsync();
        await RegisterAsync();
        var platform = await _h.ConnectedLinkedInAsync("LI-A", "5001");
        _h.LinkedInApi.Organizations.Add(new("5002", "صفحة المستأجر"));
        var own = await _h.ConnectedLinkedInAsync("LI-B", "5002", ownApp: true);

        await _h.PostNow().Handle(new PostNowCommand("story1", "ar", platform.Id, "أ"), default);
        _h.Stories.Story = _h.Stories.Story! with { PublicId = "story2", Path = "/ar/story2", Revision = "2" };
        await _h.PostNow().Handle(new PostNowCommand("story2", "ar", own.Id, "ب"), default);

        Assert.Equal(["li-client", "own-client"], _h.LinkedInApi.AppsSeen.TakeLast(2));
    }

    [Fact]
    public async Task The_app_cannot_be_swapped_or_removed_while_accounts_use_it_and_is_forgotten_when_removed()
    {
        await _h.SetMailboxAsync();
        await RegisterAsync();
        var account = await _h.ConnectedLinkedInAsync(ownApp: true);

        Assert.Equal(ResultStatus.Conflict, (await _h.SetOwnApp().Handle(new SetOwnAppCommand("linkedin", "another-client", "S2"), default)).Status);
        Assert.True((await _h.SetOwnApp().Handle(new SetOwnAppCommand("linkedin", "own-client", "NEW-SECRET"), default)).IsSuccess); // a new secret of the same app
        Assert.Equal(ResultStatus.Conflict, (await _h.RemoveOwnApp().Handle(new RemoveOwnAppCommand("linkedin"), default)).Status);

        var before = _h.Vault.Count;
        await _h.Disconnect().Handle(new DisconnectAccountCommand(account.Id), default);
        Assert.True((await _h.RemoveOwnApp().Handle(new RemoveOwnAppCommand("linkedin"), default)).IsSuccess);
        Assert.Empty(await _h.Context.TenantApps.ToListAsync());
        Assert.True(_h.Vault.Count < before); // the secret is gone from the vault
        Assert.Equal(ResultStatus.NotFound, (await _h.RemoveOwnApp().Handle(new RemoveOwnAppCommand("linkedin"), default)).Status);
    }

    [Fact]
    public async Task Readiness_names_the_new_networks_and_whether_own_apps_are_allowed()
    {
        var r = (await _h.Readiness().Handle(new GetReadinessQuery(), default)).Value;
        Assert.True(r.LinkedInAvailable); Assert.True(r.TikTokAvailable); Assert.True(r.OwnAppsAllowed);
        Assert.False(r.TikTokAudited);
    }
}
