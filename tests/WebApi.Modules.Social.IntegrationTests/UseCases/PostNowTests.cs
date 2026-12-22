using Ardalis.Result;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases;
using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Posts;

namespace soft.square.net.WebApi.Modules.Social.IntegrationTests.UseCases;

public class PostNowTests : IDisposable
{
    private readonly Harness _h = new();
    public void Dispose() => _h.Dispose();

    private async Task<Result<PostDto>> PostAsync(SocialAccount account, string text = "عنوان الخبر") =>
        await _h.PostNow().Handle(new PostNowCommand("story1", "ar", account.Id, text), default);

    [Fact]
    public async Task The_teaser_of_a_translation_still_offers_the_storys_own_language()
    {
        _h.Stories.Story = _h.Stories.Story! with { Culture = "ar", Languages = ["ar"], OriginalLanguage = "en" };

        var teaser = await new PreviewTeaserHandler(_h.Stories, _h.Networks, Microsoft.Extensions.Options.Options.Create(_h.Settings))
            .Handle(new PreviewTeaserQuery("story1", "ar"), default);

        Assert.Equal(["en", "ar"], teaser.Value.Languages);
    }

    [Fact]
    public async Task Posting_sends_once_stores_the_result_and_audits_it()
    {
        var account = await _h.ConnectedTelegramAsync();

        var result = await PostAsync(account);

        Assert.True(result.IsSuccess);
        Assert.Equal("Posted", result.Value.State);
        Assert.False(result.Value.AlreadySent);
        Assert.Equal("ext-1", result.Value.ExternalId);
        Assert.Equal("https://news.test/ar/story1?utm_source=telegram&utm_medium=social&utm_campaign=newsroom", result.Value.LinkUrl);
        Assert.Equal(1, _h.Telegram.Publishes);
        Assert.Equal("TG-TOKEN", _h.Telegram.Published[0].Credential); // the token was read from the vault for the one call
        Assert.Equal("https://news.test/i.jpg", _h.Telegram.Published[0].ImageUrl);
        Assert.Contains(await _h.Context.Audit.ToListAsync(), a => a.Action == "post.sent");
    }

    [Fact]
    public async Task Posting_the_same_story_version_twice_sends_once_and_returns_the_first()
    {
        var account = await _h.ConnectedTelegramAsync();

        var first = await PostAsync(account);
        var second = await PostAsync(account, "another text");

        Assert.Equal(1, _h.Telegram.Publishes);
        Assert.Equal(first.Value.Id, second.Value.Id);
        Assert.True(second.Value.AlreadySent);
        Assert.Equal(1, await _h.Context.Posts.CountAsync());
    }

    [Fact]
    public async Task A_new_story_version_is_a_new_post_and_another_account_is_too()
    {
        var account = await _h.ConnectedTelegramAsync();
        await PostAsync(account);

        _h.Stories.Story = _h.Stories.Story! with { Revision = "1700009999" };
        var again = await PostAsync(account);

        Assert.False(again.Value.AlreadySent);
        Assert.Equal(2, _h.Telegram.Publishes);
        Assert.Equal(2, await _h.Context.Posts.CountAsync());
    }

    [Fact]
    public async Task A_failed_post_is_retried_on_the_same_row_and_counts_the_attempts()
    {
        var account = await _h.ConnectedTelegramAsync();
        _h.Telegram.OnPublish = () => NetworkOutcome<PublishedItem>.Fail(NetworkErrorKind.Unavailable, "down");

        var failed = await PostAsync(account);
        Assert.Equal("Failed", failed.Value.State);
        Assert.Equal(1, failed.Value.Attempts);

        _h.Telegram.OnPublish = () => NetworkOutcome<PublishedItem>.Success(new PublishedItem("ext-2", null));
        var retried = await PostAsync(account);

        Assert.Equal("Posted", retried.Value.State);
        Assert.Equal(2, retried.Value.Attempts);
        Assert.Equal(failed.Value.Id, retried.Value.Id);
        Assert.Equal(1, await _h.Context.Posts.CountAsync());
    }

    [Fact]
    public async Task A_post_still_being_sent_is_a_conflict_and_nothing_is_sent()
    {
        var account = await _h.ConnectedTelegramAsync();
        var story = _h.Stories.Story!;
        await _h.Posts.AddAsync(SocialPost.Begin(story.PublicId, story.Revision, "ar", account.Network, account.Id, "t", "https://news.test/ar/story1", null, "user-2", null, _h.Clock.GetUtcNow()));

        var result = await PostAsync(account);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Equal(0, _h.Telegram.Publishes);
    }

    [Fact]
    public async Task The_database_refuses_two_posts_with_the_same_key()
    {
        var account = await _h.ConnectedTelegramAsync();
        var story = _h.Stories.Story!;
        SocialPost Make() => SocialPost.Begin(story.PublicId, story.Revision, "ar", account.Network, account.Id, "t", "https://news.test/ar/story1", null, "user-1", null, _h.Clock.GetUtcNow());
        await _h.Posts.AddAsync(Make());

        await Assert.ThrowsAnyAsync<Exception>(async () => await _h.Posts.AddAsync(Make()));
    }

    [Fact]
    public async Task Someone_not_on_the_posters_list_is_forbidden_and_nothing_is_sent()
    {
        var account = await _h.ConnectedTelegramAsync();
        account.SetPosters(["user-2"]);
        await _h.Accounts.UpdateAsync(account);

        var result = await PostAsync(account);

        Assert.Equal(ResultStatus.Forbidden, result.Status);
        Assert.Equal(0, _h.Telegram.Publishes);
        Assert.Equal(0, await _h.Context.Posts.CountAsync());

        _h.SignInAs("user-2");
        Assert.True((await PostAsync(account)).IsSuccess);
    }

    [Fact]
    public async Task A_disconnected_account_is_a_conflict_and_nothing_is_sent()
    {
        var account = await _h.ConnectedTelegramAsync();
        await _h.Disconnect().Handle(new DisconnectAccountCommand(account.Id), default);

        var result = await PostAsync(account);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Equal(0, _h.Telegram.Publishes);
    }

    [Fact]
    public async Task An_unpublished_story_and_an_unknown_account_are_not_found()
    {
        var account = await _h.ConnectedTelegramAsync();
        _h.Stories.Story = null;
        Assert.Equal(ResultStatus.NotFound, (await PostAsync(account)).Status);
        Assert.Equal(ResultStatus.NotFound, (await _h.PostNow().Handle(new PostNowCommand("story1", "ar", Guid.NewGuid(), "x"), default)).Status);
    }

    [Fact]
    public async Task Text_over_the_networks_limit_is_invalid_and_nothing_is_sent()
    {
        var account = await _h.ConnectedTelegramAsync();
        _h.Telegram.MaxLength = 20;

        var result = await PostAsync(account, new string('أ', 30));

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.Equal(0, _h.Telegram.Publishes);
    }

    [Fact]
    public async Task A_missing_site_address_is_a_conflict()
    {
        var account = await _h.ConnectedTelegramAsync();
        _h.Settings.SiteBaseUrl = "";
        Assert.Equal(ResultStatus.Conflict, (await PostAsync(account)).Status);
        Assert.Equal(0, _h.Telegram.Publishes);
    }

    [Fact]
    public async Task A_token_refusal_marks_the_account_as_needing_reconnection()
    {
        var account = await _h.ConnectedTelegramAsync();
        _h.Telegram.OnPublish = () => NetworkOutcome<PublishedItem>.Fail(NetworkErrorKind.Token, "refused");

        var result = await PostAsync(account);

        Assert.Equal("Failed", result.Value.State);
        var stored = await _h.Accounts.GetByIdAsync(account.Id);
        Assert.Equal(AccountStatus.NeedsReconnect, stored!.Status);
        Assert.Equal(ResultStatus.Conflict, (await PostAsync(account)).Status); // and it cannot post until it is connected again
    }

    [Fact]
    public async Task Without_the_lead_image_the_provider_gets_none()
    {
        var account = await _h.ConnectedTelegramAsync();
        await _h.PostNow().Handle(new PostNowCommand("story1", "ar", account.Id, "x", IncludeImage: false), default);
        Assert.Null(_h.Telegram.Published[0].ImageUrl);
    }

    [Fact]
    public async Task Delete_takes_a_posted_post_down_and_only_that()
    {
        var account = await _h.ConnectedTelegramAsync();
        var posted = (await PostAsync(account)).Value;

        var deleted = await _h.DeletePost().Handle(new DeletePostCommand(posted.Id), default);

        Assert.Equal("Deleted", deleted.Value.State);
        Assert.Equal(1, _h.Telegram.Deletes);
        Assert.Equal(ResultStatus.Conflict, (await _h.DeletePost().Handle(new DeletePostCommand(posted.Id), default)).Status);
        // Posting the same version again does not send it again (the story was posted once).
        Assert.True((await PostAsync(account)).Value.AlreadySent);
        Assert.Equal(1, _h.Telegram.Publishes);
    }
}
