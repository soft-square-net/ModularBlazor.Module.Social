using Ardalis.Result;
using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Settings;

namespace soft.square.net.WebApi.Modules.Social.IntegrationTests.UseCases;

public class SettingsTests : IDisposable
{
    private readonly Harness _h = new();
    public void Dispose() => _h.Dispose();

    [Fact]
    public async Task Nothing_is_set_at_first_and_the_primary_domain_comes_from_the_legal_reader()
    {
        var settings = (await _h.GetSettings().Handle(new GetSettingsQuery(), default)).Value;
        Assert.Null(settings.ContactMailbox);
        Assert.False(settings.PlatformAppsReady);
        Assert.Equal("news.example", settings.PrimaryDomain);
    }

    [Fact]
    public async Task Setting_the_mailbox_stores_it_and_audits_the_change_with_the_old_and_new_value()
    {
        await _h.SetMailboxAsync("first@example.com");
        var result = await _h.UpdateSettings().Handle(new UpdateSettingsCommand("  second@example.com "), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("second@example.com", result.Value.ContactMailbox);
        Assert.True(result.Value.PlatformAppsReady);
        Assert.Equal("user-1", result.Value.UpdatedBy);
        Assert.Equal(1, await _h.Context.Settings.CountAsync());
        var audit = (await _h.Context.Audit.Where(a => a.Action == "settings.changed").ToListAsync()).Select(a => a.Detail).ToList();
        Assert.Equal(2, audit.Count);
        Assert.Contains(audit, d => d!.Contains("first@example.com") && d.Contains("second@example.com"));
    }

    [Fact]
    public async Task Saving_the_same_mailbox_again_is_not_audited_again()
    {
        await _h.SetMailboxAsync();
        await _h.SetMailboxAsync();
        Assert.Equal(1, await _h.Context.Audit.CountAsync(a => a.Action == "settings.changed"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-email")]
    [InlineData("a@b")]
    [InlineData("Name <a@example.com>")]
    [InlineData("a@example.com, b@example.com")]
    [InlineData("a b@example.com")]
    public async Task An_invalid_mailbox_is_refused_and_nothing_is_stored_or_audited(string value)
    {
        var result = await _h.UpdateSettings().Handle(new UpdateSettingsCommand(value), default);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.Equal(0, await _h.Context.Settings.CountAsync());
        Assert.Equal(0, await _h.Context.Audit.CountAsync());
    }

    [Fact]
    public async Task Facebook_cannot_start_until_the_mailbox_is_set()
    {
        var blocked = await _h.StartFacebook().Handle(new StartFacebookCommand(), default);
        Assert.Equal(ResultStatus.Conflict, blocked.Status);
        Assert.Contains("contact mailbox", blocked.Errors.Single());

        await _h.SetMailboxAsync();
        Assert.True((await _h.StartFacebook().Handle(new StartFacebookCommand(), default)).IsSuccess);
    }

    [Fact]
    public async Task Without_a_signer_facebook_is_blocked_but_a_telegram_channel_still_connects()
    {
        await _h.SetMailboxAsync();
        _h.Legal.HasSigner = false;

        var facebook = await _h.StartFacebook().Handle(new StartFacebookCommand(), default);
        Assert.Equal(ResultStatus.Conflict, facebook.Status);
        Assert.Contains("Signer", facebook.Errors.Single());

        var viaConnector = await _h.Connector.ConnectAsync("facebook", "PAGE-TOKEN", "page-1", default);
        Assert.Equal(ResultStatus.Conflict, viaConnector.Status);
        Assert.Equal(0, _h.Facebook.Connects);

        Assert.True((await _h.Connector.ConnectAsync("telegram", "TG-TOKEN", "@newsroom", default)).IsSuccess);

        var handler = new GetReadinessHandler(_h.Legal, Microsoft.Extensions.Options.Options.Create(_h.Settings), _h.Networks, _h.Apps, _h.Budget);
        var readiness = (await handler.Handle(new GetReadinessQuery(), default)).Value;
        Assert.True(readiness.CanConnect);
        Assert.False(readiness.CanConnectFacebook);
        Assert.Contains("Signer", readiness.LegalEntity.MissingForPlatformApps);
        Assert.Null(readiness.LegalEntity.Signer);

        _h.Legal.HasSigner = true;
        Assert.True((await _h.StartFacebook().Handle(new StartFacebookCommand(), default)).IsSuccess);
    }

    [Fact]
    public async Task The_settings_answer_carries_the_signer_read_only()
    {
        var signer = (await _h.GetSettings().Handle(new GetSettingsQuery(), default)).Value.LegalEntity.Signer!;
        Assert.Equal("D. Head", signer.DisplayName);
        Assert.Equal("Development", signer.UnitNameEn);
    }

    [Fact]
    public async Task Readiness_says_whether_the_mailbox_is_set()
    {
        var handler = new GetReadinessHandler(_h.Legal, Microsoft.Extensions.Options.Options.Create(_h.Settings), _h.Networks, _h.Apps, _h.Budget);
        Assert.False((await handler.Handle(new GetReadinessQuery(), default)).Value.ContactMailboxSet);
        await _h.SetMailboxAsync();
        Assert.True((await handler.Handle(new GetReadinessQuery(), default)).Value.ContactMailboxSet);
    }

    [Fact]
    public async Task Another_tenant_has_its_own_settings()
    {
        await _h.SetMailboxAsync();
        using var db = new Data.SocialDatabase();
        await using var other = db.For("globex");
        Assert.Equal(0, await other.Settings.CountAsync());
    }

    [Fact]
    public async Task The_legal_page_addresses_appear_only_when_the_details_the_pages_need_are_all_there()
    {
        // No mailbox yet: the pages would answer 503, so no addresses.
        Assert.Null((await _h.GetSettings().Handle(new GetSettingsQuery(), default)).Value.LegalUrls);

        await _h.SetMailboxAsync();
        var urls = (await _h.GetSettings().Handle(new GetSettingsQuery(), default)).Value.LegalUrls!;
        Assert.Equal("https://news.example/api/social/legal/privacy", urls.PrivacyUrl);
        Assert.Equal("https://news.example/api/social/legal/terms", urls.TermsUrl);
        Assert.Equal("https://news.example/api/social/legal/data-deletion", urls.DataDeletionUrl);
        Assert.Equal("https://news.example/api/social/legal/meta/data-deletion", urls.MetaDeletionCallbackUrl);
    }

    [Fact]
    public async Task An_incomplete_organisation_or_a_missing_domain_shows_no_addresses()
    {
        await _h.SetMailboxAsync();
        _h.Legal.Complete = false;
        Assert.Null((await _h.GetSettings().Handle(new GetSettingsQuery(), default)).Value.LegalUrls);

        _h.Legal.Complete = true;
        _h.Legal.Domain = null;
        Assert.Null((await _h.GetSettings().Handle(new GetSettingsQuery(), default)).Value.LegalUrls);
    }

    [Fact]
    public async Task The_configured_base_address_is_what_the_settings_show_too()
    {
        _h.Settings.Legal.BaseUrl = "https://legal.example.org/";
        await _h.SetMailboxAsync();
        var urls = (await _h.GetSettings().Handle(new GetSettingsQuery(), default)).Value.LegalUrls!;
        Assert.Equal("https://legal.example.org/api/social/legal/terms", urls.TermsUrl);
        // and saving the mailbox returns the same answer
        Assert.NotNull((await _h.UpdateSettings().Handle(new UpdateSettingsCommand("other@example.com"), default)).Value.LegalUrls);
    }
}
