using System.Text.Json;
using Carter;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Stats;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Legal;
using soft.square.net.WebApi.Modules.Social.UseCases.Settings;
using soft.square.net.WebApi.Modules.Social.Web;

namespace soft.square.net.WebApi.Modules.Social.IntegrationTests.UseCases;

/// <summary>Carries out a removal in several "tenants" (here: several harnesses, each with its own database), as <c>TenantsErasure</c> does over the tenant directory.</summary>
public sealed class AcrossHarnesses(params Harness[] harnesses) : IMetaErasure
{
    public int Calls;
    public Exception? FailWith { get; set; }
    public async Task<ErasureResult> EraseAsync(IReadOnlyCollection<string> networks, string platformUserId, CancellationToken ct, bool byExternalId = false)
    {
        Calls++;
        if (FailWith is { } failure) throw failure;
        var total = ErasureResult.None;
        foreach (var h in harnesses) total = total.Plus(await h.Erasure.EraseAsync(networks, platformUserId, ct, byExternalId));
        return total;
    }
}

/// <summary>Disconnects in several "tenants" (one harness, one database each), as <c>TenantsDeauthorization</c> does over the tenant directory.</summary>
public sealed class DeauthAcrossHarnesses(params Harness[] harnesses) : IMetaDeauthorization
{
    public Exception? FailWith { get; set; }
    public async Task<int> DisconnectAsync(IReadOnlyCollection<string> networks, string platformUserId, CancellationToken ct, bool byExternalId = false)
    {
        if (FailWith is { } failure) throw failure;
        var total = 0;
        foreach (var h in harnesses) total += await h.Deauthorizer.DisconnectAsync(networks, platformUserId, ct, byExternalId);
        return total;
    }
}

/// <summary>
/// The module's route table (<see cref="SocialRoutes"/>, as the host maps it) over an in-memory HTTP server: the public legal pages and Meta's data-deletion
/// callback, with the real services over SQLite. No network is touched.
/// </summary>
public sealed class LegalHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    public HttpClient Client { get; }

    private LegalHost(WebApplication app) { _app = app; Client = app.GetTestClient(); }

    public static async Task<LegalHost> StartAsync(Harness h, IMetaDeauthorization? deauthorization = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddScoped(_ => h.Pages);
        builder.Services.AddScoped(_ => h.Deletions);
        builder.Services.AddScoped(_ => h.DeauthorizationOver(deauthorization ?? new DeauthAcrossHarnesses(h)));
        builder.Services.AddScoped(_ => new TikTokWebhookService(deauthorization ?? new DeauthAcrossHarnesses(h), new AcrossHarnesses(h), Microsoft.Extensions.Options.Options.Create(h.Settings), h.Clock, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance));
        // The other routes of the table take these as services; they are never called here.
        builder.Services.AddSingleton(NSubstitute.Substitute.For<Mediator.ISender>());
        builder.Services.AddSingleton<soft.square.net.WebApi.Contracts.Workflows.WorkflowEventGuard>(_ => null!);
        builder.Services.AddSingleton<soft.square.net.WebApi.Contracts.Workflows.WorkflowCommandGuard>(_ => null!);
        builder.Services.AddSingleton<soft.square.net.WebApi.Contracts.Workflows.WorkflowApproversGuard>(_ => null!);
        builder.Services.AddSingleton<soft.square.net.WebApi.Modules.Social.UseCases.Approval.PostWorkflowRecords>(_ => null!);
        builder.Services.AddSingleton<soft.square.net.WebApi.Modules.Social.UseCases.Approval.ApprovalWorkflow>(_ => null!);
        var app = builder.Build();
        ((ICarterModule)new SocialRoutes()).AddRoutes(app.MapGroup("/api/social"));
        await app.StartAsync();
        return new LegalHost(app);
    }

    public Task<HttpResponseMessage> PostFormAsync(string signedRequest, string path = "/api/social/legal/meta/data-deletion") =>
        Client.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string> { ["signed_request"] = signedRequest }));

    public async ValueTask DisposeAsync() { Client.Dispose(); await _app.DisposeAsync(); }
}

public class LegalPagesAndDeletionTests : IAsyncLifetime
{
    private const string UserId = "100000000000001";
    private const string Secret = "fake-app-secret"; // Harness.Settings.Facebook.AppSecret
    private readonly Harness _h = new();
    private LegalHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await LegalHost.StartAsync(_h);
    public async ValueTask DisposeAsync() { await _host.DisposeAsync(); _h.Dispose(); }

    private static string Signed(string userId = UserId, string secret = Secret, string algorithm = "HMAC-SHA256") =>
        MetaSignedRequest.Sign($$"""{"algorithm":"{{algorithm}}","issued_at":1766000000,"user_id":"{{userId}}"}""", secret);

    private async Task ReadyAsync(string mailbox = "press@example.com")
    {
        await _h.SetMailboxAsync(mailbox);
        await _h.RefreshLegalCopyAsync();
    }

    private async Task<SocialAccount> ConnectAsync(string network, string target, string? person, string token = "PAGE-TOKEN", Harness? on = null)
    {
        var h = on ?? _h;
        var result = await h.Connector.ConnectAsync(network, token, target, default, platformUserId: person);
        Assert.True(result.IsSuccess, string.Join(";", result.Errors));
        return await h.Context.Accounts.AsNoTracking().SingleAsync(a => a.Network == network && a.ExternalId == target);
    }

    // ---- the pages ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("/api/social/legal/privacy")]
    [InlineData("/api/social/legal/terms")]
    public async Task Privacy_and_terms_say_plainly_that_they_are_not_ready_before_the_organisation_details_are_known(string path)
    {
        var response = await _host.Client.GetAsync(path);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("3600", response.Headers.GetValues("Retry-After").Single());
        Assert.Contains("lang=\"ar\" dir=\"rtl\"", html);
        Assert.Contains("غير متاحة بعد", html);
        Assert.Contains("<li>Organization</li>", html);
        Assert.Contains("<li>ContactMailbox</li>", html);
    }

    [Fact]
    public async Task A_complete_organisation_gets_the_privacy_policy_in_Arabic_right_to_left_by_default()
    {
        await ReadyAsync();
        var response = await _host.Client.GetAsync("/api/social/legal/privacy");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html; charset=utf-8", response.Content.Headers.ContentType!.ToString());
        Assert.Contains("<html lang=\"ar\" dir=\"rtl\">", html);
        Assert.Contains("شركة الأخبار المحدودة", html);
        Assert.Contains("<a href=\"mailto:press@example.com\">press@example.com</a>", html);
        Assert.Contains("180", html); // the comment retention it states is the module's setting
        Assert.Contains("news.example", html);
        Assert.DoesNotContain("غير مكتملة", html); // nothing to apologise for
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task English_is_asked_for_with_lang_and_an_unknown_language_falls_back_to_Arabic()
    {
        await ReadyAsync();
        var en = await (await _host.Client.GetAsync("/api/social/legal/privacy?lang=en")).Content.ReadAsStringAsync();
        var odd = await (await _host.Client.GetAsync("/api/social/legal/privacy?lang=fr")).Content.ReadAsStringAsync();

        Assert.Contains("<html lang=\"en\" dir=\"ltr\">", en);
        Assert.Contains("News Company Ltd", en);
        Assert.Contains("Privacy policy", en);
        Assert.Contains("<html lang=\"ar\" dir=\"rtl\">", odd);
    }

    [Fact]
    public async Task The_terms_page_is_served_in_both_languages_with_the_organisation_named()
    {
        await ReadyAsync();
        var ar = await (await _host.Client.GetAsync("/api/social/legal/terms")).Content.ReadAsStringAsync();
        var en = await (await _host.Client.GetAsync("/api/social/legal/terms?lang=en")).Content.ReadAsStringAsync();

        Assert.Contains("شروط الخدمة", ar);
        Assert.Contains("شركة الأخبار المحدودة", ar);
        Assert.Contains("Terms of service", en);
        Assert.Contains("News Company Ltd", en);
        Assert.Contains("Meta Platform Terms", en);
    }

    [Fact]
    public async Task An_incomplete_organisation_is_named_not_papered_over_and_the_deletion_page_still_works()
    {
        _h.Legal.Complete = false;
        await ReadyAsync();
        var privacy = await _host.Client.GetAsync("/api/social/legal/privacy?lang=en");
        var privacyHtml = await privacy.Content.ReadAsStringAsync();
        var deletion = await _host.Client.GetAsync("/api/social/legal/data-deletion?lang=en");
        var deletionHtml = await deletion.Content.ReadAsStringAsync();

        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, privacy.StatusCode);
        Assert.Contains("<li>LegalName</li>", privacyHtml);
        Assert.Contains("<li>TaxId</li>", privacyHtml);
        Assert.Contains("will not show blanks or made-up text", privacyHtml);
        Assert.DoesNotContain("Who we are", privacyHtml); // none of the policy text, only the notice

        Assert.Equal(System.Net.HttpStatusCode.OK, deletion.StatusCode); // the right to have data deleted is never switched off
        Assert.Contains("not complete yet", deletionHtml);
        Assert.Contains("LegalName", deletionHtml);
    }

    [Fact]
    public async Task A_missing_contact_mailbox_is_reported_as_missing_and_never_rendered_as_a_blank_link()
    {
        await _h.RefreshLegalCopyAsync(); // organisation complete, mailbox never set
        var response = await _host.Client.GetAsync("/api/social/legal/terms?lang=en");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("<li>ContactMailbox</li>", html);
        Assert.DoesNotContain("mailto:", html);
    }

    [Fact]
    public async Task Whatever_Organization_says_is_encoded_never_written_as_markup()
    {
        _h.Legal.NameEn = "<script>alert('x')</script> & Sons";
        await ReadyAsync();
        var html = await (await _host.Client.GetAsync("/api/social/legal/privacy?lang=en")).Content.ReadAsStringAsync();

        Assert.DoesNotContain("<script>alert", html);
        Assert.Contains("&lt;script&gt;alert(&#39;x&#39;)&lt;/script&gt; &amp; Sons", html);
    }

    [Fact]
    public async Task The_pages_carry_a_strict_content_policy_and_are_not_cached_or_sniffed()
    {
        await ReadyAsync();
        var response = await _host.Client.GetAsync("/api/social/legal/privacy");

        Assert.Contains("default-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-store", response.Headers.GetValues("Cache-Control").Single());
    }

    [Fact]
    public async Task The_pages_link_to_each_other_on_the_organisations_primary_domain()
    {
        await ReadyAsync();
        var html = await (await _host.Client.GetAsync("/api/social/legal/privacy?lang=en")).Content.ReadAsStringAsync();

        Assert.Contains("href=\"https://news.example/api/social/legal/privacy?lang=en\"", html);
        Assert.Contains("href=\"https://news.example/api/social/legal/terms?lang=en\"", html);
        Assert.Contains("href=\"https://news.example/api/social/legal/data-deletion?lang=en\"", html);
    }

    [Fact]
    public async Task The_configured_base_address_wins_and_without_any_domain_the_requests_own_address_is_used()
    {
        _h.Settings.Legal.BaseUrl = "https://legal.example.org/";
        await ReadyAsync();
        var configured = await (await _host.Client.GetAsync("/api/social/legal/data-deletion?lang=en")).Content.ReadAsStringAsync();
        Assert.Contains("href=\"https://legal.example.org/api/social/legal/privacy?lang=en\"", configured);

        _h.Settings.Legal.BaseUrl = "";
        _h.Legal.Domain = null;
        await _h.RefreshLegalCopyAsync();
        var fallback = await (await _host.Client.GetAsync("/api/social/legal/data-deletion?lang=en")).Content.ReadAsStringAsync();
        Assert.Contains("href=\"http://localhost/api/social/legal/privacy?lang=en\"", fallback);
        Assert.Contains("Domains", fallback); // and it says the domain is what is missing
    }

    [Fact]
    public async Task The_deletion_page_explains_the_ways_to_delete_and_offers_a_status_form_in_both_languages()
    {
        await ReadyAsync();
        var ar = await (await _host.Client.GetAsync("/api/social/legal/data-deletion")).Content.ReadAsStringAsync();
        var en = await (await _host.Client.GetAsync("/api/social/legal/data-deletion?lang=en")).Content.ReadAsStringAsync();

        Assert.Contains("كيف تحذف بياناتك", ar);
        Assert.Contains("رمز التأكيد", ar);
        Assert.Contains("How to delete your data", en);
        Assert.Contains("action=\"https://news.example/api/social/legal/data-deletion/status\"", en);
        Assert.Contains("name=\"code\"", en);
        Assert.Contains("pattern=\"[0-9a-fA-F]{32}\"", en);
        Assert.Contains("mailto:press@example.com", en);
    }

    [Fact]
    public async Task A_visit_to_the_Accounts_or_Settings_data_refreshes_the_copy_but_an_unreadable_Organization_never_replaces_a_good_one()
    {
        await ReadyAsync();
        Assert.Equal("News Company Ltd", (await _h.Context.LegalSnapshots.AsNoTracking().SingleAsync()).LegalNameEn);

        _h.Legal.NameEn = "News Company Renamed";
        await _h.Readiness().Handle(new GetReadinessQuery(), default); // the Accounts page
        Assert.Equal("News Company Renamed", (await _h.Context.LegalSnapshots.AsNoTracking().SingleAsync()).LegalNameEn);

        _h.Legal.Unreadable = true;
        await _h.GetSettings().Handle(new GetSettingsQuery(), default); // Organization is down: the copy stays
        var kept = await _h.Context.LegalSnapshots.AsNoTracking().SingleAsync();
        Assert.Equal("News Company Renamed", kept.LegalNameEn);
        Assert.Empty(kept.MissingFields);
    }

    // ---- Meta's callback ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_correctly_signed_request_is_queued_and_answered_with_the_url_and_the_confirmation_code()
    {
        await ReadyAsync();
        var response = await _host.PostFormAsync(Signed());
        var body = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);
        var code = json.RootElement.GetProperty("confirmation_code").GetString()!;
        var url = json.RootElement.GetProperty("url").GetString()!;

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(32, code.Length);
        Assert.True(code.All(Uri.IsHexDigit));
        Assert.Equal($"https://news.example/api/social/legal/data-deletion/status?code={code}", url);
        Assert.Equal(2, json.RootElement.EnumerateObject().Count()); // exactly what Meta reads
        Assert.DoesNotContain(Secret, body);

        var stored = await _h.Context.DeletionRequests.AsNoTracking().SingleAsync();
        Assert.Equal(code, stored.Code);
        Assert.Equal(DeletionStatus.Pending, stored.Status);
        Assert.Equal(UserId, stored.PlatformUserId);
        var audit = string.Join("|", (await _h.Context.Audit.AsNoTracking().ToListAsync()).Select(a => a.Action + ":" + a.Detail));
        Assert.Contains("deletion.received", audit);
        Assert.DoesNotContain(UserId, audit);
    }

    [Fact]
    public async Task The_same_person_asking_again_gets_the_same_code_and_no_second_request()
    {
        await ReadyAsync();
        string Code(string body) => JsonDocument.Parse(body).RootElement.GetProperty("confirmation_code").GetString()!;
        var first = Code(await (await _host.PostFormAsync(Signed())).Content.ReadAsStringAsync());
        var second = Code(await (await _host.PostFormAsync(Signed())).Content.ReadAsStringAsync());
        var other = Code(await (await _host.PostFormAsync(Signed("100000000000002"))).Content.ReadAsStringAsync());

        Assert.Equal(first, second);
        Assert.NotEqual(first, other);
        Assert.Equal(2, await _h.Context.DeletionRequests.CountAsync());
    }

    [Fact]
    public async Task A_request_signed_with_another_secret_is_refused_and_nothing_is_stored()
    {
        var response = await _host.PostFormAsync(Signed(secret: "wrong-secret"));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await _h.Context.DeletionRequests.ToListAsync());
        Assert.DoesNotContain(UserId, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_tampered_payload_or_algorithm_or_a_missing_user_is_refused()
    {
        var parts = Signed().Split('.');
        var tampered = parts[0] + "." + MetaSignedRequest.Sign($$"""{"algorithm":"HMAC-SHA256","user_id":"999"}""", Secret).Split('.')[1];

        foreach (var bad in new[] { tampered, Signed(algorithm: "HMAC-SHA1"), MetaSignedRequest.Sign("""{"algorithm":"HMAC-SHA256"}""", Secret), "garbage", "a.b", "." })
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await _host.PostFormAsync(bad)).StatusCode);
        Assert.Empty(await _h.Context.DeletionRequests.ToListAsync());
    }

    [Fact]
    public async Task The_callback_takes_only_a_small_form_post()
    {
        var json = await _host.Client.PostAsync("/api/social/legal/meta/data-deletion", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
        var big = await _host.PostFormAsync(new string('a', Web.Legal.ReceiveMetaDeletion.MaxBody + 1));
        var empty = await _host.Client.PostAsync("/api/social/legal/meta/data-deletion", new FormUrlEncodedContent(new Dictionary<string, string>()));

        Assert.Equal(System.Net.HttpStatusCode.UnsupportedMediaType, json.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.MethodNotAllowed, (await _host.Client.GetAsync("/api/social/legal/meta/data-deletion")).StatusCode);
    }

    [Fact]
    public async Task Without_a_configured_app_secret_the_callback_says_so_and_stores_nothing()
    {
        _h.Settings.Facebook.AppSecret = "";
        var response = await _host.PostFormAsync(Signed(secret: "x"));
        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Empty(await _h.Context.DeletionRequests.ToListAsync());
    }

    [Fact]
    public async Task The_callback_needs_no_sign_in_and_no_permission()
    {
        // The test server has no authentication at all: it is reachable by anonymous callers, as Meta's server is.
        await ReadyAsync();
        Assert.Equal(System.Net.HttpStatusCode.OK, (await _host.PostFormAsync(Signed())).StatusCode);
    }

    // ---- the status page ---------------------------------------------------------------------------------------------------

    private async Task<string> RequestAsync(string user = UserId) =>
        JsonDocument.Parse(await (await _host.PostFormAsync(Signed(user))).Content.ReadAsStringAsync()).RootElement.GetProperty("confirmation_code").GetString()!;

    [Fact]
    public async Task The_status_page_shows_pending_then_completed_with_a_count_and_never_the_user_id()
    {
        await ReadyAsync();
        await ConnectAsync(SocialNetworkKeys.Facebook, "page-1", UserId);
        var code = await RequestAsync();

        var pending = await _host.Client.GetAsync($"/api/social/legal/data-deletion/status?code={code}&lang=en");
        var pendingHtml = await pending.Content.ReadAsStringAsync();
        Assert.Equal(System.Net.HttpStatusCode.OK, pending.StatusCode);
        Assert.Contains("has not finished yet", pendingHtml);
        Assert.Contains(code, pendingHtml);

        Assert.Equal(1, await _h.Deletions.ProcessDueAsync(new AcrossHarnesses(_h), 20, default));

        var done = await (await _host.Client.GetAsync($"/api/social/legal/data-deletion/status?code={code}&lang=en")).Content.ReadAsStringAsync();
        var doneAr = await (await _host.Client.GetAsync($"/api/social/legal/data-deletion/status?code={code}")).Content.ReadAsStringAsync();
        Assert.Contains("The deletion is complete.", done);
        Assert.Contains("<dt>Accounts disconnected</dt><dd>1</dd>", done);
        Assert.Contains("اكتمل الحذف.", doneAr);
        Assert.Contains("dir=\"rtl\"", doneAr);
        Assert.DoesNotContain(UserId, done + doneAr + pendingHtml);
    }

    [Theory]
    [InlineData("00000000000000000000000000000000")] // well formed, nobody was given it
    [InlineData("not-a-code")]
    [InlineData("")]
    public async Task An_unknown_or_malformed_code_is_a_404_with_a_plain_message(string code)
    {
        var response = await _host.Client.GetAsync($"/api/social/legal/data-deletion/status?code={code}&lang=en");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("There is no request with this code", html);
        Assert.Contains("Data deletion request status", html);
    }

    [Fact]
    public async Task A_status_lookup_without_a_code_is_a_404_not_an_error()
    {
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await _host.Client.GetAsync("/api/social/legal/data-deletion/status")).StatusCode);
    }

    // ---- the removal -------------------------------------------------------------------------------------------------------

    private async Task<(SocialAccount Account, SocialPost Post)> WithDataAsync(string network, string target, string person, Harness? on = null)
    {
        var h = on ?? _h;
        var account = await ConnectAsync(network, target, person, "TOKEN-" + target, h);
        var post = SocialPost.Draft("story-" + target, "rev", "ar", network, account.Id, "نص", "https://news.test/s", null, Guid.NewGuid(), 1, h.Clock.Now);
        await h.Posts.AddAsync(post, default);
        await h.Comments.AddAsync(SocialComment.Read(post.Id, network, "c-" + target, null, "قارئ", "تعليق", h.Clock.Now, h.Clock.Now), default);
        await h.Metrics.AddAsync(SocialMetric.Start(post.Id, network, h.Clock.Now), default);
        return (account, post);
    }

    [Fact]
    public async Task Removing_a_person_disconnects_their_accounts_and_deletes_the_token_the_comments_and_the_numbers_but_not_other_peoples()
    {
        await ReadyAsync();
        var (mine, minePost) = await WithDataAsync(SocialNetworkKeys.Facebook, "page-1", UserId);
        var (insta, _) = await WithDataAsync(SocialNetworkKeys.Instagram, "ig-1", UserId); // Instagram is Meta's too
        var (others, othersPost) = await WithDataAsync(SocialNetworkKeys.Facebook, "page-2", "100000000000002");
        var tokenRef = (await _h.Context.Accounts.AsNoTracking().SingleAsync(a => a.Id == mine.Id)).SecretRef!;
        Assert.True(_h.Vault.Holds(tokenRef));
        var code = await RequestAsync();

        Assert.Equal(1, await _h.Deletions.ProcessDueAsync(new AcrossHarnesses(_h), 20, default));

        var after = await _h.Context.Accounts.AsNoTracking().ToListAsync();
        foreach (var gone in new[] { mine.Id, insta.Id })
        {
            var a = after.Single(x => x.Id == gone);
            Assert.Equal(AccountStatus.Disconnected, a.Status);
            Assert.Null(a.SecretRef);
            Assert.Null(a.PlatformUserId);
        }
        Assert.False(_h.Vault.Holds(tokenRef)); // the token is gone from the vault, not only unlinked
        Assert.Equal(AccountStatus.Connected, after.Single(x => x.Id == others.Id).Status);
        Assert.Equal("100000000000002", after.Single(x => x.Id == others.Id).PlatformUserId);
        Assert.NotNull(after.Single(x => x.Id == others.Id).SecretRef);

        var comments = await _h.Context.Comments.AsNoTracking().ToListAsync();
        Assert.Equal([othersPost.Id], comments.Select(c => c.PostId));
        var metrics = await _h.Context.Metrics.AsNoTracking().ToListAsync();
        Assert.Equal([othersPost.Id], metrics.Select(m => m.PostId));
        Assert.NotNull(await _h.Context.Posts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == minePost.Id)); // the stories' posts stay: they are the newsroom's

        var request = await _h.Context.DeletionRequests.AsNoTracking().SingleAsync();
        Assert.Equal(code, request.Code);
        Assert.Equal(DeletionStatus.Completed, request.Status);
        Assert.Equal(2, request.AccountsRemoved);
        Assert.Equal(2, request.CommentsDeleted);
        Assert.Null(request.PlatformUserId); // forgotten once done
        Assert.NotNull(request.CompletedAt);

        var audit = string.Join("|", (await _h.Context.Audit.AsNoTracking().ToListAsync()).Select(a => a.Detail));
        Assert.DoesNotContain(UserId, audit);
        Assert.DoesNotContain("TOKEN-page-1", audit);
    }

    [Fact]
    public async Task A_person_with_accounts_in_several_tenants_is_removed_from_all_of_them()
    {
        using var other = new Harness();
        await ReadyAsync();
        var (a, _) = await WithDataAsync(SocialNetworkKeys.Facebook, "page-1", UserId);
        var (b, _) = await WithDataAsync(SocialNetworkKeys.Facebook, "page-9", UserId, other);
        await RequestAsync();

        await _h.Deletions.ProcessDueAsync(new AcrossHarnesses(_h, other), 20, default);

        Assert.Equal(AccountStatus.Disconnected, (await _h.Context.Accounts.AsNoTracking().SingleAsync(x => x.Id == a.Id)).Status);
        Assert.Equal(AccountStatus.Disconnected, (await other.Context.Accounts.AsNoTracking().SingleAsync(x => x.Id == b.Id)).Status);
        Assert.Equal(2, (await _h.Context.DeletionRequests.AsNoTracking().SingleAsync()).AccountsRemoved);
        Assert.Empty(await other.Context.Comments.ToListAsync());
    }

    [Fact]
    public async Task A_removal_that_fails_stays_open_keeps_the_user_id_and_succeeds_on_the_next_pass()
    {
        await ReadyAsync();
        var (account, _) = await WithDataAsync(SocialNetworkKeys.Facebook, "page-1", UserId);
        var code = await RequestAsync();
        var erasure = new AcrossHarnesses(_h) { FailWith = new InvalidOperationException("tenant 2 is down: TOKEN-page-1") };

        Assert.Equal(0, await _h.Deletions.ProcessDueAsync(erasure, 20, default));
        var failed = await _h.Context.DeletionRequests.AsNoTracking().SingleAsync();
        Assert.Equal(DeletionStatus.Failed, failed.Status);
        Assert.Equal(1, failed.Attempts);
        Assert.Equal(UserId, failed.PlatformUserId);
        Assert.DoesNotContain("TOKEN", failed.LastError); // the exception's text is not stored
        Assert.Contains("will be tried again", await (await _host.Client.GetAsync($"/api/social/legal/data-deletion/status?code={code}&lang=en")).Content.ReadAsStringAsync());

        erasure.FailWith = null;
        Assert.Equal(1, await _h.Deletions.ProcessDueAsync(erasure, 20, default));
        Assert.Equal(DeletionStatus.Completed, (await _h.Context.DeletionRequests.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(AccountStatus.Disconnected, (await _h.Context.Accounts.AsNoTracking().SingleAsync(x => x.Id == account.Id)).Status);
        Assert.Equal(0, await _h.Deletions.ProcessDueAsync(erasure, 20, default)); // nothing left to do, and a done request is never run again
    }

    [Fact]
    public async Task An_account_connected_through_the_tenants_own_app_is_not_touched_by_the_platform_apps_callback()
    {
        await ReadyAsync();
        var own = SocialAccount.Connect(Guid.NewGuid(), SocialNetworkKeys.Facebook, "page-own", "Own", "vault:own", "user-1", _h.Clock.Now, ownApp: true, platformUserId: UserId);
        await _h.Accounts.AddAsync(own, default);
        await RequestAsync();

        await _h.Deletions.ProcessDueAsync(new AcrossHarnesses(_h), 20, default);

        var kept = await _h.Context.Accounts.AsNoTracking().SingleAsync(a => a.Id == own.Id);
        Assert.Equal(AccountStatus.Connected, kept.Status);
        Assert.Equal("vault:own", kept.SecretRef);
    }

    // ---- who signed in, kept at connect time -------------------------------------------------------------------------------

    private async Task<SocialAccount> ConnectThroughFacebookAsync()
    {
        var state = OAuthState.Start(Guid.NewGuid(), "state-1", SocialNetworkKeys.Facebook, "user-1", "vault:verifier", _h.Clock.Now);
        await _h.States.AddAsync(state, default);
        var done = await _h.FacebookPages.ListOrConnectAsync(state, "USER-TOKEN", null, default);
        Assert.True(done.IsSuccess);
        return await _h.Context.Accounts.AsNoTracking().SingleAsync();
    }

    [Fact]
    public async Task The_Facebook_sign_in_keeps_the_id_of_the_person_who_signed_in_so_the_callback_can_find_the_account()
    {
        var account = await ConnectThroughFacebookAsync();
        Assert.Equal("100000000000001", account.PlatformUserId);
    }

    [Fact]
    public async Task When_Meta_does_not_answer_with_the_user_id_the_account_still_connects_without_it()
    {
        _h.OAuth.UserId = null;
        var account = await ConnectThroughFacebookAsync();
        Assert.Equal(AccountStatus.Connected, account.Status);
        Assert.Null(account.PlatformUserId);
    }

    [Fact]
    public async Task Connecting_again_keeps_the_known_person_when_the_new_sign_in_cannot_name_one()
    {
        var first = await ConnectAsync(SocialNetworkKeys.Facebook, "page-1", UserId);
        await _h.Connector.ConnectAsync(SocialNetworkKeys.Facebook, "NEW-TOKEN", "page-1", default, platformUserId: null);
        var again = await _h.Context.Accounts.AsNoTracking().SingleAsync(a => a.Id == first.Id);
        Assert.Equal(UserId, again.PlatformUserId);
    }

    // ---- the route table ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_legal_routes_are_mapped_by_the_module_route_table_and_nothing_else_answers_there()
    {
        await ReadyAsync();
        foreach (var path in new[] { "privacy", "terms", "data-deletion", "data-deletion/status?code=" + new string('a', 32) })
            Assert.NotEqual(System.Net.HttpStatusCode.MethodNotAllowed, (await _host.Client.GetAsync("/api/social/legal/" + path)).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await _host.Client.GetAsync("/api/social/legal/other")).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await _host.Client.GetAsync("/legal/privacy")).StatusCode); // only under the module's prefix
    }
}
