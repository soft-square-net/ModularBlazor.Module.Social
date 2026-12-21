using System.Text.Json;
using Ardalis.Result;
using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Contracts.Workflows;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Approval;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases.Rules;
using soft.square.net.WebApi.Modules.Social.UseCases.Videos;

namespace soft.square.net.WebApi.Modules.Social.IntegrationTests.UseCases;

/// <summary>YouTube videos (S4) over the fakes: no account, no key and no network call.</summary>
public class VideoTests : IDisposable
{
    private readonly Harness _h = new();
    private static readonly Guid Unit = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private const string File = "https://news.test/media/story1.mp4";
    public void Dispose() => _h.Dispose();

    private VideoInput Input(Guid account, string title = "تقرير اليوم", string description = "ملخص التقرير", string? privacy = null, Guid? unit = null, string source = File) =>
        new("story1", "ar", account, title, description, ["أخبار", "تقرير"], privacy, false, source, UnitId: unit ?? Unit);

    private async Task<(SocialAccount Account, VideoDto Video)> DraftAsync(string? privacy = null, string title = "تقرير اليوم")
    {
        await _h.SetMailboxAsync();
        var account = await _h.ConnectedYouTubeAsync();
        var made = await _h.CreateVideo().Handle(new CreateVideoDraftCommand(Input(account.Id, title, privacy: privacy)), default);
        Assert.True(made.IsSuccess, string.Join(";", made.Errors));
        return (account, made.Value);
    }

    /// <summary>The approval as the domain ends it (the workflow itself is tested in ApprovalTests and once below).</summary>
    private async Task<SocialPost> ApprovedAsync(Guid postId)
    {
        var post = await _h.Context.Posts.SingleAsync(p => p.Id == postId);
        var submitted = await _h.SubmitPost().Handle(new SubmitPostCommand(postId), default);
        Assert.True(submitted.IsSuccess, string.Join(";", submitted.Errors));
        post.Approve("approver-1", _h.Clock.Now);
        await _h.Posts.UpdateAsync(post);
        return post;
    }

    // ---- the draft

    [Fact]
    public async Task A_draft_is_made_and_nothing_is_uploaded()
    {
        var (account, video) = await DraftAsync();

        Assert.Equal("Draft", video.State);
        Assert.Equal("private", video.Privacy); // the default is the safe one
        Assert.True(video.RequiresApproval);
        Assert.Equal(["أخبار", "تقرير"], video.Tags);
        Assert.Contains("utm_source=youtube", video.LinkUrl);
        Assert.Null(video.VideoId);
        Assert.Equal(0, _h.YouTube.Uploads);
        Assert.Equal(account.Id, video.AccountId);
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == "video.drafted");
        Assert.False(video.ApiProjectAudited);
    }

    [Fact]
    public async Task A_draft_is_refused_for_a_bad_file_address_account_title_or_size()
    {
        await _h.SetMailboxAsync();
        var youtube = await _h.ConnectedYouTubeAsync();
        var telegram = await _h.ConnectedTelegramAsync();
        var create = _h.CreateVideo();

        var elsewhere = await create.Handle(new CreateVideoDraftCommand(Input(youtube.Id, source: "https://evil.example/v.mp4")), default);
        var notYouTube = await create.Handle(new CreateVideoDraftCommand(Input(telegram.Id)), default);
        var markup = await create.Handle(new CreateVideoDraftCommand(Input(youtube.Id, title: "<script>")), default);
        var noTitle = await create.Handle(new CreateVideoDraftCommand(Input(youtube.Id, title: " ")), default);
        var tooLong = await create.Handle(new CreateVideoDraftCommand(Input(youtube.Id, description: new string('م', 2600))), default); // 5,200 bytes in UTF-8
        var badPrivacy = await create.Handle(new CreateVideoDraftCommand(Input(youtube.Id, privacy: "secret")), default);

        Assert.All(new[] { elsewhere, notYouTube, markup, noTitle, tooLong, badPrivacy }, r => Assert.Equal(ResultStatus.Invalid, r.Status));
        Assert.Empty(await _h.Context.Posts.ToListAsync());
    }

    [Fact]
    public async Task The_allowed_hosts_setting_widens_where_a_file_may_come_from()
    {
        await _h.SetMailboxAsync();
        var youtube = await _h.ConnectedYouTubeAsync();
        _h.Settings.YouTube.SourceHosts = "media.example.com";

        var allowed = await _h.CreateVideo().Handle(new CreateVideoDraftCommand(Input(youtube.Id, source: "https://media.example.com/a.mp4")), default);
        var site = await _h.CreateVideo().Handle(new CreateVideoDraftCommand(Input(youtube.Id)), default); // the site's own host is no longer listed

        Assert.True(allowed.IsSuccess);
        Assert.Equal(ResultStatus.Invalid, site.Status);
    }

    [Fact]
    public async Task Post_now_and_rules_refuse_a_YouTube_account()
    {
        await _h.SetMailboxAsync();
        var youtube = await _h.ConnectedYouTubeAsync();

        var now = await _h.PostNow().Handle(new PostNowCommand("story1", "ar", youtube.Id, "نص"), default);
        var rule = await _h.CreateRule().Handle(new CreateRuleCommand(new RuleInput("r", youtube.Id, true, ["ar"], null, null, "{title}")), default);

        Assert.Equal(ResultStatus.Invalid, now.Status);
        Assert.Equal(ResultStatus.Invalid, rule.Status);
        Assert.Equal(0, _h.YouTube.Uploads);
    }

    // ---- approval, then the upload

    [Fact]
    public async Task An_unapproved_video_is_not_uploaded()
    {
        var (_, video) = await DraftAsync();

        var sent = await _h.SendPost().Handle(new SendPostCommand(video.PostId), default);

        Assert.Equal(ResultStatus.Conflict, sent.Status);
        Assert.Equal(0, _h.YouTube.Uploads);
    }

    [Fact]
    public async Task An_approved_video_uploads_once_and_the_video_id_is_saved_on_the_post()
    {
        var (account, video) = await DraftAsync(privacy: "public");
        await ApprovedAsync(video.PostId);

        var sent = await _h.SendPost().Handle(new SendPostCommand(video.PostId), default);
        var again = await _h.SendPost().Handle(new SendPostCommand(video.PostId), default);

        Assert.Equal("Posted", sent.Value.State);
        Assert.Equal("dQw4w9WgXcQ", sent.Value.ExternalId); // the video id on the SocialPost
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", sent.Value.ExternalUrl);
        Assert.True(again.Value.AlreadySent);
        Assert.Equal(1, _h.YouTube.Uploads);
        Assert.Equal("YT-REFRESH-TOKEN", _h.YouTube.TokensSeen.Last()); // the stored refresh token is what the client got
        Assert.Contains("https://news.test/ar/story1", _h.YouTube.Descriptions.Single()); // the description carries the story's link
        Assert.Contains("ملخص التقرير", _h.YouTube.Descriptions.Single());
        var stored = await _h.Context.Videos.SingleAsync();
        Assert.Equal("dQw4w9WgXcQ", stored.VideoId);
        Assert.Equal(VideoPrivacy.Public, stored.ActualPrivacy);
        Assert.False(stored.PrivateUntilAudit);
        Assert.Null(stored.UploadSessionRef);
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == "post.sent" && a.AccountId == account.Id);
    }

    [Fact]
    public async Task The_whole_workflow_decides_a_video_like_any_other_post()
    {
        var (_, video) = await DraftAsync();
        var post = await _h.Context.Posts.SingleAsync();
        await _h.SubmitPost().Handle(new SubmitPostCommand(video.PostId), default);
        Assert.Equal(SocialPostState.PendingApproval, post.State);
        _h.AsEngine();
        var confirm = await _h.EventGuard.CheckAsync(_h.Manifest, new WorkflowEventCall("submitted", 1, post.Id.ToString(), new(post.ApprovalOccurrence!, "wr-1", post.RecordRef, post.Area)), _h.Records);
        Assert.Null(confirm.Refusal);
        await _h.Workflow.ConfirmSubmittedAsync(confirm.Accepted!, default);

        var envelope = new WorkflowCommandEnvelope("cmd-1", "wr-1", post.RecordRef, post.Area, post.Version, new WorkflowCommandDecision("approver-1", "task-1"), null);
        var check = await _h.CommandGuard.CheckAsync(_h.Manifest, new WorkflowCommandCall("approve", 1, post.Id.ToString(), envelope), _h.Records);
        Assert.Null(check.Refusal);
        var (response, failed) = await _h.Workflow.ApplyAsync(check.Accepted!, default);
        _h.SignInAs("user-1");
        var sent = await _h.SendPost().Handle(new SendPostCommand(video.PostId), default);

        Assert.Null(failed);
        Assert.Equal("approved", response!.Outcome);
        Assert.Equal("Posted", sent.Value.State);
    }

    [Fact]
    public async Task An_approved_video_can_be_scheduled_and_the_scheduler_uploads_it()
    {
        var (_, video) = await DraftAsync();
        await ApprovedAsync(video.PostId);

        var scheduled = await _h.SchedulePost().Handle(new SchedulePostCommand(video.PostId, _h.Clock.Now.AddMinutes(5)), default);
        Assert.Equal(0, await _h.Runner.RunDueAsync("a", default)); // not due yet
        _h.Clock.Advance(TimeSpan.FromMinutes(6));
        var sent = await _h.Runner.RunDueAsync("a", default);

        Assert.Equal("Scheduled", scheduled.Value.State);
        Assert.Equal(1, sent);
        Assert.Equal("dQw4w9WgXcQ", (await _h.Context.Posts.SingleAsync()).ExternalId);
    }

    // ---- the resumable upload

    [Fact]
    public async Task A_failed_upload_keeps_its_session_and_resumes_from_the_confirmed_bytes()
    {
        var (_, video) = await DraftAsync();
        await ApprovedAsync(video.PostId);
        _h.YouTube.FailAtBytes = 8;

        var failed = await _h.SendPost().Handle(new SendPostCommand(video.PostId), default);

        Assert.Equal("Failed", failed.Value.State);
        var stored = await _h.Context.Videos.SingleAsync();
        Assert.Equal(8, stored.BytesUploaded);
        Assert.Equal(10, stored.TotalBytes);
        var sessionRef = stored.UploadSessionRef;
        Assert.NotNull(sessionRef);
        var address = await _h.Vault.RevealAsync(new("x", "y", "z"), stored.UploadSessionRef!, default);
        Assert.StartsWith("https://upload.test/session/", address); // the address is in the vault, the row holds only its reference
        Assert.DoesNotContain("upload.test", stored.UploadSessionRef);

        var resumed = await _h.SendPost().Handle(new SendPostCommand(video.PostId), default);

        Assert.Equal("Posted", resumed.Value.State);
        Assert.Equal(1, _h.YouTube.SessionsStarted); // the same session, not a second upload
        Assert.Contains(8L, _h.YouTube.OpenedAt); // the file was opened at the confirmed offset
        Assert.NotNull(_h.YouTube.Requests.Last().ResumeSessionUri);
        Assert.Null((await _h.Context.Videos.SingleAsync()).UploadSessionRef);
        Assert.False(_h.Vault.Holds(sessionRef!)); // the session address is forgotten once the video is on YouTube
    }

    [Fact]
    public async Task An_expired_session_starts_the_upload_again()
    {
        var (_, video) = await DraftAsync();
        await ApprovedAsync(video.PostId);
        _h.YouTube.FailAtBytes = 4;
        await _h.SendPost().Handle(new SendPostCommand(video.PostId), default);
        _h.YouTube.ExpireSessions();

        var again = await _h.SendPost().Handle(new SendPostCommand(video.PostId), default);

        Assert.Equal("Posted", again.Value.State);
        Assert.Equal(2, _h.YouTube.SessionsStarted);
        Assert.Equal(1, _h.YouTube.SessionsLost);
        Assert.Equal(2, await _h.Context.Audit.CountAsync(a => a.Action == "video.upload-started"));
    }

    [Fact]
    public async Task A_scheduled_upload_that_fails_for_a_while_is_tried_again_and_keeps_its_progress()
    {
        var (_, video) = await DraftAsync();
        await ApprovedAsync(video.PostId);
        await _h.SchedulePost().Handle(new SchedulePostCommand(video.PostId, _h.Clock.Now.AddMinutes(1)), default);
        _h.Clock.Advance(TimeSpan.FromMinutes(2));
        _h.YouTube.FailAtBytes = 4;

        await _h.Runner.RunDueAsync("a", default);

        var post = await _h.Context.Posts.SingleAsync();
        Assert.Equal(SocialPostState.Scheduled, post.State); // rescheduled, not failed
        Assert.True(post.DueAt > _h.Clock.Now);
        Assert.Equal(4, (await _h.Context.Videos.SingleAsync()).BytesUploaded);

        _h.Clock.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal(1, await _h.Runner.RunDueAsync("a", default));
        Assert.Equal(1, _h.YouTube.SessionsStarted);
    }

    [Fact]
    public async Task A_refused_token_fails_the_post_and_asks_to_connect_again()
    {
        var (account, video) = await DraftAsync();
        await ApprovedAsync(video.PostId);
        _h.YouTube.UploadError = new NetworkError(NetworkErrorKind.Token, "YouTube refused the channel's access. Connect the account again.");

        var failed = await _h.SendPost().Handle(new SendPostCommand(video.PostId), default);

        Assert.Equal("Failed", failed.Value.State);
        Assert.Equal(AccountStatus.NeedsReconnect, (await _h.Accounts.GetByIdAsync(account.Id))!.Status);
    }

    // ---- the audit limit and the embed

    [Fact]
    public async Task A_video_kept_private_by_YouTube_is_marked_and_not_embeddable()
    {
        var (account, video) = await DraftAsync(privacy: "public");
        await ApprovedAsync(video.PostId);
        _h.YouTube.ForcePrivacy = VideoPrivacy.Private; // an API project Google has not audited

        var sent = await _h.SendPost().Handle(new SendPostCommand(video.PostId), default);
        var shown = (await _h.GetVideo().Handle(new GetVideoQuery(video.PostId), default)).Value;
        var embeds = (await _h.ListEmbeds().Handle(new ListEmbedsQuery("story1"), default)).Value;

        Assert.Equal("Posted", sent.Value.State);
        Assert.True(shown.PrivateUntilAudit);
        Assert.Equal("private", shown.ActualPrivacy);
        Assert.Equal("public", shown.Privacy);
        Assert.False(shown.ApiProjectAudited);
        var embed = Assert.Single(embeds);
        Assert.False(embed.Embeddable);
        Assert.Equal("private-until-audit", embed.Reason);
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == "video.private-until-audit" && a.AccountId == account.Id);
        var readiness = await new GetReadinessHandler(_h.Legal, Microsoft.Extensions.Options.Options.Create(_h.Settings), _h.Networks, _h.Apps, _h.Budget).Handle(new GetReadinessQuery(), default);
        Assert.True(readiness.Value.YouTubeAvailable);
        Assert.False(readiness.Value.YouTubeApiAudited); // the UI says so before anyone uploads
    }

    [Fact]
    public async Task A_public_video_gets_an_embed_link_snippet_and_a_notice_other_modules_can_read()
    {
        var (_, video) = await DraftAsync(privacy: "public", title: "\"تقرير\" & <أخبار>".Replace("<", "").Replace(">", ""));
        await ApprovedAsync(video.PostId);
        await _h.SendPost().Handle(new SendPostCommand(video.PostId), default);

        var embeds = (await _h.ListEmbeds().Handle(new ListEmbedsQuery("story1"), default)).Value;
        var shown = (await _h.GetVideo().Handle(new GetVideoQuery(video.PostId), default)).Value;

        var embed = Assert.Single(embeds);
        Assert.True(embed.Embeddable);
        Assert.Null(embed.Reason);
        Assert.Equal("https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ", embed.EmbedUrl);
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", embed.WatchUrl);
        Assert.StartsWith("<iframe", embed.Html);
        Assert.Contains("src=\"https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ\"", embed.Html);
        Assert.Contains("&quot;تقرير&quot; &amp; أخبار", embed.Html); // the title is encoded: it cannot break out of the attribute
        Assert.Equal(embed, shown.Embed);

        var notice = Assert.Single(_h.Events.Published, e => e.Type == "social.video-published.v1");
        var data = notice.Data.GetRawText();
        Assert.Contains("dQw4w9WgXcQ", data);
        Assert.DoesNotContain("YT-REFRESH-TOKEN", data);
        Assert.DoesNotContain("upload.test", data); // never the session address
    }

    [Fact]
    public async Task The_embed_host_is_a_setting_and_only_posted_videos_of_that_story_are_listed()
    {
        _h.Settings.YouTube.EmbedHost = "www.youtube.com";
        var (account, video) = await DraftAsync(privacy: "unlisted");
        await ApprovedAsync(video.PostId);
        var draftOnly = await _h.CreateVideo().Handle(new CreateVideoDraftCommand(Input(account.Id, title: "ثانٍ")), default); // never uploaded
        Assert.True(draftOnly.IsSuccess);
        await _h.SendPost().Handle(new SendPostCommand(video.PostId), default);

        var embeds = (await _h.ListEmbeds().Handle(new ListEmbedsQuery("story1"), default)).Value;
        var other = (await _h.ListEmbeds().Handle(new ListEmbedsQuery("story2"), default)).Value;

        var one = Assert.Single(embeds);
        Assert.StartsWith("https://www.youtube.com/embed/", one.EmbedUrl);
        Assert.True(one.Embeddable); // unlisted plays in an embed
        Assert.Empty(other);
        Assert.Equal(ResultStatus.Invalid, (await _h.ListEmbeds().Handle(new ListEmbedsQuery(" "), default)).Status);
    }

    [Fact]
    public async Task A_posted_video_deleted_on_YouTube_is_no_longer_listed()
    {
        var (_, video) = await DraftAsync(privacy: "public");
        await ApprovedAsync(video.PostId);
        await _h.SendPost().Handle(new SendPostCommand(video.PostId), default);

        var deleted = await _h.DeletePost().Handle(new DeletePostCommand(video.PostId), default);

        Assert.Equal("Deleted", deleted.Value.State);
        Assert.Equal("dQw4w9WgXcQ", _h.YouTube.DeletedVideo);
        Assert.Empty((await _h.ListEmbeds().Handle(new ListEmbedsQuery("story1"), default)).Value);
    }

    [Fact]
    public async Task The_video_list_shows_the_progress_and_never_a_secret()
    {
        var (_, video) = await DraftAsync();
        await ApprovedAsync(video.PostId);
        _h.YouTube.FailAtBytes = 8;
        await _h.SendPost().Handle(new SendPostCommand(video.PostId), default);

        var page = (await _h.ListVideos().Handle(new ListVideosQuery(), default)).Value;

        var item = Assert.Single(page.Items);
        Assert.Equal(8, item.BytesUploaded);
        Assert.Equal("Failed", item.State);
        var json = JsonSerializer.Serialize(page);
        Assert.DoesNotContain("YT-REFRESH-TOKEN", json);
        Assert.DoesNotContain("upload.test", json);
        Assert.DoesNotContain("SessionRef", json);
    }

    // ---- changing a draft

    [Fact]
    public async Task Changing_an_approved_video_takes_the_approval_back()
    {
        var (account, video) = await DraftAsync();
        var post = await ApprovedAsync(video.PostId);
        Assert.Equal(SocialPostState.Approved, post.State);

        var changed = await _h.UpdateVideo().Handle(new UpdateVideoCommand(video.PostId, Input(account.Id, title: "عنوان جديد", privacy: "public")), default);
        var sent = await _h.SendPost().Handle(new SendPostCommand(video.PostId), default);

        Assert.True(changed.IsSuccess, string.Join(";", changed.Errors));
        Assert.Equal("Draft", changed.Value.State);
        Assert.Equal("عنوان جديد", changed.Value.Title);
        Assert.Equal("public", changed.Value.Privacy);
        Assert.Equal(ResultStatus.Conflict, sent.Status); // it needs approving again
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == "video.changed");
    }

    [Fact]
    public async Task A_video_waiting_for_approval_or_already_on_YouTube_cannot_be_changed()
    {
        var (account, video) = await DraftAsync();
        await _h.SubmitPost().Handle(new SubmitPostCommand(video.PostId), default);

        var pending = await _h.UpdateVideo().Handle(new UpdateVideoCommand(video.PostId, Input(account.Id, title: "x")), default);
        var post = await _h.Context.Posts.SingleAsync();
        post.Approve("approver-1", _h.Clock.Now);
        await _h.Posts.UpdateAsync(post);
        await _h.SendPost().Handle(new SendPostCommand(video.PostId), default);
        var posted = await _h.UpdateVideo().Handle(new UpdateVideoCommand(video.PostId, Input(account.Id, title: "y")), default);

        Assert.Equal(ResultStatus.Conflict, pending.Status);
        Assert.Equal(ResultStatus.Conflict, posted.Status);
    }

    [Fact]
    public async Task A_story_taken_down_still_blocks_the_upload()
    {
        var (_, video) = await DraftAsync();
        await ApprovedAsync(video.PostId);
        var post = await _h.Context.Posts.SingleAsync();
        post.NoteStoryEvent(StoryEventKinds.Unpublished, 5, _h.Clock.Now);
        await _h.Posts.UpdateAsync(post);

        var sent = await _h.SendPost().Handle(new SendPostCommand(video.PostId), default);

        Assert.Equal(ResultStatus.Conflict, sent.Status);
        Assert.Equal(0, _h.YouTube.Uploads);
    }

    // ---- connecting the channel

    [Fact]
    public async Task The_channel_is_connected_through_the_Google_sign_in_and_only_the_refresh_token_is_kept_in_the_vault()
    {
        await _h.SetMailboxAsync();
        var start = await _h.StartYouTube().Handle(new StartYouTubeCommand(), default);
        Assert.True(start.IsSuccess, string.Join(";", start.Errors));
        Assert.StartsWith("https://google.test/auth?state=", start.Value.AuthorizeUrl);

        var done = await _h.CompleteYouTube().Handle(new CompleteYouTubeCommand("the-code", start.Value.State), default);

        Assert.True(done.IsSuccess, string.Join(";", done.Errors));
        Assert.Equal("youtube", done.Value.Network);
        Assert.Equal("قناة الأخبار", done.Value.DisplayName);
        Assert.True(done.Value.HasToken);
        Assert.DoesNotContain("YT-REFRESH-TOKEN", JsonSerializer.Serialize(done.Value));
        Assert.NotNull(_h.YouTubeOAuth.LastVerifier);
        var account = await _h.Context.Accounts.SingleAsync();
        Assert.DoesNotContain("YT-REFRESH-TOKEN", account.SecretRef); // a reference, not the token
        Assert.Equal("YT-REFRESH-TOKEN", await _h.Secrets.RevealTokenAsync(account.Id, account.SecretRef!, default));

        var again = await _h.CompleteYouTube().Handle(new CompleteYouTubeCommand("the-code", start.Value.State), default);
        Assert.Equal(ResultStatus.Forbidden, again.Status); // a sign-in is used once
        Assert.Equal(1, _h.YouTubeOAuth.Exchanges);
    }

    [Fact]
    public async Task The_sign_in_is_gated_like_Facebook_and_a_state_of_another_network_or_user_is_refused()
    {
        var notReady = await _h.StartYouTube().Handle(new StartYouTubeCommand(), default); // the contact mailbox is not set
        await _h.SetMailboxAsync();
        _h.Settings.YouTube.ClientSecret = "";
        var notConfigured = await _h.StartYouTube().Handle(new StartYouTubeCommand(), default);
        _h.Settings.YouTube.ClientSecret = "fake-client-secret";
        _h.Legal.HasSigner = false;
        var noSigner = await _h.StartYouTube().Handle(new StartYouTubeCommand(), default);
        _h.Legal.HasSigner = true;
        var start = await _h.StartYouTube().Handle(new StartYouTubeCommand(), default);
        _h.SignInAs("user-2");
        var stranger = await _h.CompleteYouTube().Handle(new CompleteYouTubeCommand("c", start.Value.State), default);
        _h.SignInAs("user-1");
        var facebook = await _h.StartFacebook().Handle(new StartFacebookCommand(), default);
        var wrongNetwork = await _h.CompleteYouTube().Handle(new CompleteYouTubeCommand("c", facebook.Value.State), default);

        Assert.Equal(ResultStatus.Conflict, notReady.Status);
        Assert.Equal(ResultStatus.Conflict, notConfigured.Status);
        Assert.Equal(ResultStatus.Conflict, noSigner.Status);
        Assert.Equal(ResultStatus.Forbidden, stranger.Status);
        Assert.Equal(ResultStatus.Forbidden, wrongNetwork.Status);
        Assert.Equal(0, _h.YouTubeOAuth.Exchanges);
    }
}
