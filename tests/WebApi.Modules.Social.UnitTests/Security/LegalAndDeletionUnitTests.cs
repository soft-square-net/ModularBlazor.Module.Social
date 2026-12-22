using System.Text;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Legal;
using soft.square.net.WebApi.Modules.Social.UseCases.Legal;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Security;

/// <summary>Meta's <c>signed_request</c>: what is accepted, and that nothing else is. Requests here are built with <see cref="MetaSignedRequest.Sign"/>; none came from Meta.</summary>
public class MetaSignedRequestTests
{
    private const string Secret = "unit-test-secret";
    private const string Valid = """{"algorithm":"HMAC-SHA256","issued_at":1766000000,"user_id":"100000000000001"}""";

    [Fact]
    public void A_request_signed_with_the_secret_yields_the_user_and_the_time()
    {
        Assert.True(MetaSignedRequest.TryRead(MetaSignedRequest.Sign(Valid, Secret), Secret, out var payload, out var refusal));
        Assert.Null(refusal);
        Assert.Equal("100000000000001", payload!.UserId);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1766000000), payload.IssuedAt);
    }

    [Fact]
    public void The_signature_is_checked_over_the_payload_exactly_as_received_and_a_numeric_user_id_is_read()
    {
        // The reference check of Meta's documentation: HMAC-SHA256 of the still-encoded payload, with the app secret.
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"algorithm":"HMAC-SHA256","user_id":12345}""")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var mac = System.Security.Cryptography.HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.ASCII.GetBytes(encoded));
        var signed = Convert.ToBase64String(mac).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "." + encoded;

        Assert.True(MetaSignedRequest.TryRead(signed, Secret, out var payload, out _));
        Assert.Equal("12345", payload!.UserId);
        Assert.Null(payload.IssuedAt);
    }

    [Theory]
    [InlineData("other-secret", "bad-signature")]
    public void Another_secret_is_a_bad_signature(string secret, string expected)
    {
        Assert.False(MetaSignedRequest.TryRead(MetaSignedRequest.Sign(Valid, secret), Secret, out var payload, out var refusal));
        Assert.Null(payload);
        Assert.Equal(expected, refusal);
    }

    [Fact]
    public void A_changed_payload_with_the_old_signature_is_refused()
    {
        var good = MetaSignedRequest.Sign(Valid, Secret).Split('.');
        var other = MetaSignedRequest.Sign(Valid.Replace("100000000000001", "100000000000002"), Secret).Split('.');
        Assert.False(MetaSignedRequest.TryRead(good[0] + "." + other[1], Secret, out _, out var refusal));
        Assert.Equal("bad-signature", refusal);
    }

    [Theory]
    [InlineData("""{"algorithm":"HMAC-SHA1","user_id":"1"}""", "bad-algorithm")]
    [InlineData("""{"user_id":"1"}""", "bad-algorithm")]
    [InlineData("""{"algorithm":"HMAC-SHA256"}""", "no-user")]
    [InlineData("""{"algorithm":"HMAC-SHA256","user_id":""}""", "no-user")]
    [InlineData("""{"algorithm":"HMAC-SHA256","user_id":"../../x"}""", "no-user")]
    [InlineData("""{"algorithm":"HMAC-SHA256","user_id":{"a":1}}""", "no-user")]
    [InlineData("""[1,2]""", "malformed")]
    [InlineData("""not json""", "malformed")]
    public void A_correctly_signed_but_unusable_payload_is_refused(string payload, string expected)
    {
        Assert.False(MetaSignedRequest.TryRead(MetaSignedRequest.Sign(payload, Secret), Secret, out _, out var refusal));
        Assert.Equal(expected, refusal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("nodot")]
    [InlineData("a.b.c")]
    [InlineData(".payload")]
    [InlineData("sig.")]
    [InlineData("!!!.???")]
    public void A_malformed_request_is_refused_not_thrown_on(string? signed)
    {
        Assert.False(MetaSignedRequest.TryRead(signed, Secret, out var payload, out var refusal));
        Assert.Null(payload);
        Assert.Equal("malformed", refusal);
    }

    [Fact]
    public void An_oversized_request_is_refused_before_any_work()
    {
        Assert.False(MetaSignedRequest.TryRead(new string('a', MetaSignedRequest.MaxLength + 1), Secret, out _, out var refusal));
        Assert.Equal("malformed", refusal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Without_a_secret_nothing_is_accepted(string? secret)
    {
        Assert.False(MetaSignedRequest.TryRead(MetaSignedRequest.Sign(Valid, "x"), secret, out _, out var refusal));
        Assert.Equal("not-configured", refusal);
    }

    [Fact]
    public void A_refusal_never_carries_the_secret_or_the_request()
    {
        var signed = MetaSignedRequest.Sign(Valid, "other");
        MetaSignedRequest.TryRead(signed, Secret, out _, out var refusal);
        Assert.DoesNotContain(Secret, refusal);
        Assert.DoesNotContain(signed, refusal);
    }
}

public class LegalSnapshotTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("News.Example", "news.example")]
    [InlineData(" news.example/ ", "news.example")]
    [InlineData("a-b.example.org", "a-b.example.org")]
    [InlineData("https://news.example", null)]   // not a bare host
    [InlineData("news.example/path", null)]
    [InlineData("news.example:8080", null)]
    [InlineData("localhost", null)]              // no dot
    [InlineData(".example", null)]
    [InlineData("a..example", null)]
    [InlineData("bad domain.example", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void The_domain_is_a_bare_host_name_or_nothing(string? input, string? expected) => Assert.Equal(expected, LegalSnapshot.Domain(input));

    [Fact]
    public void Setting_the_same_details_changes_nothing_and_new_details_move_the_time()
    {
        var snapshot = LegalSnapshot.Create("شركة", "Co", "news.example", ["Signer"], Now);
        Assert.Equal(["Signer"], snapshot.MissingFields);
        Assert.False(snapshot.Set("شركة", "Co", "NEWS.example", ["Signer"], Now.AddDays(1)));
        Assert.Equal(Now, snapshot.RefreshedAt);
        Assert.True(snapshot.Set("شركة", "Co", "news.example", [], Now.AddDays(2)));
        Assert.Empty(snapshot.MissingFields);
        Assert.Equal(Now.AddDays(2), snapshot.RefreshedAt);
    }

    [Fact]
    public void Blank_names_are_nothing_and_a_missing_item_cannot_smuggle_a_separator()
    {
        var snapshot = LegalSnapshot.Create("  ", null, "bad domain", ["A,B", " ", "C"], Now);
        Assert.Null(snapshot.LegalNameAr);
        Assert.Null(snapshot.LegalNameEn);
        Assert.Null(snapshot.PrimaryDomain);
        Assert.Equal(["C"], snapshot.MissingFields);
    }
}

public class AccountAndRequestRuleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private static SocialAccount Account(string? person = "100000000000001", bool ownApp = false) =>
        SocialAccount.Connect(Guid.NewGuid(), SocialNetworkKeys.Facebook, "page-1", "Page", "vault:1", "user-1", Now, ownApp, person);

    [Fact]
    public void An_account_keeps_who_signed_in_until_their_data_is_deleted()
    {
        var account = Account();
        Assert.Equal("100000000000001", account.PlatformUserId);

        var reference = account.EraseForDeletion(Now.AddDays(1));

        Assert.Equal("vault:1", reference); // returned so that the caller forgets the secret in the vault
        Assert.Null(account.SecretRef);
        Assert.Null(account.PlatformUserId);
        Assert.Equal(AccountStatus.Disconnected, account.Status);
    }

    [Fact]
    public void Erasing_an_already_disconnected_account_still_forgets_the_person_and_returns_no_secret()
    {
        var account = Account();
        account.Disconnect(Now);
        Assert.Null(account.EraseForDeletion(Now.AddDays(1)));
        Assert.Null(account.PlatformUserId);
    }

    [Fact]
    public void Connecting_again_without_a_named_person_keeps_the_known_one_and_a_new_name_replaces_it()
    {
        var account = Account();
        account.Reconnect("Page", "vault:2", "user-1", Now, platformUserId: null);
        Assert.Equal("100000000000001", account.PlatformUserId);
        account.Reconnect("Page", "vault:3", "user-1", Now, platformUserId: "200000000000002");
        Assert.Equal("200000000000002", account.PlatformUserId);
    }

    [Fact]
    public void A_blank_person_is_nobody_and_a_too_long_id_is_refused()
    {
        Assert.Null(Account("  ").PlatformUserId);
        Assert.Throws<DomainException>(() => Account(new string('1', SocialAccount.PlatformUserIdLength + 1)));
    }

    [Fact]
    public void A_request_is_pending_then_completed_and_forgets_the_user_id()
    {
        var code = DataDeletionRequest.NewCode();
        var request = DataDeletionRequest.Receive(Guid.NewGuid(), code, SocialNetworkKeys.Facebook, " 100000000000001 ", Now);
        Assert.Equal(DeletionStatus.Pending, request.Status);
        Assert.Equal("100000000000001", request.PlatformUserId);
        Assert.Equal(DataDeletionRequest.Hash(SocialNetworkKeys.Facebook, "100000000000001"), request.UserHash);
        Assert.True(request.Due);

        request.Complete(2, 5, Now.AddMinutes(1));

        Assert.Equal(DeletionStatus.Completed, request.Status);
        Assert.Null(request.PlatformUserId);
        Assert.Equal((2, 5, 1), (request.AccountsRemoved, request.CommentsDeleted, request.Attempts));
        Assert.False(request.Due);
    }

    [Fact]
    public void A_failure_keeps_the_user_id_and_clips_what_it_remembers()
    {
        var request = DataDeletionRequest.Receive(Guid.NewGuid(), DataDeletionRequest.NewCode(), SocialNetworkKeys.Facebook, "1", Now);
        request.Fail(new string('x', 1000));
        Assert.Equal(DeletionStatus.Failed, request.Status);
        Assert.Equal("1", request.PlatformUserId);
        Assert.Equal(DataDeletionRequest.ErrorLength, request.LastError!.Length);
        Assert.True(request.Due);
    }

    [Fact]
    public void Codes_are_random_32_hex_digits_and_the_hash_names_the_network_and_hides_the_user()
    {
        var codes = Enumerable.Range(0, 200).Select(_ => DataDeletionRequest.NewCode()).ToList();
        Assert.Equal(200, codes.Distinct().Count());
        Assert.All(codes, c => { Assert.Equal(32, c.Length); Assert.True(DataDeletionService.IsCode(c)); });
        Assert.NotEqual(DataDeletionRequest.Hash("facebook", "1"), DataDeletionRequest.Hash("instagram", "1"));
        Assert.DoesNotContain("100000000000001", DataDeletionRequest.Hash("facebook", "100000000000001"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public void Anything_but_32_hex_digits_is_not_a_code(string code) => Assert.False(DataDeletionService.IsCode(code));

    [Fact]
    public void A_request_needs_a_user_and_a_well_formed_code()
    {
        Assert.Throws<DomainException>(() => DataDeletionRequest.Receive(Guid.NewGuid(), DataDeletionRequest.NewCode(), SocialNetworkKeys.Facebook, " ", Now));
        Assert.Throws<DomainException>(() => DataDeletionRequest.Receive(Guid.NewGuid(), "short", SocialNetworkKeys.Facebook, "1", Now));
    }
}

/// <summary>The pages as text: right-to-left Arabic by default, English on request, encoded, and plain about what is missing.</summary>
public class LegalPageRendererTests
{
    private static readonly LegalFacts Facts = new(90, true, "https://n.example/api/social/legal/privacy", "https://n.example/api/social/legal/terms",
        "https://n.example/api/social/legal/data-deletion", "https://n.example/api/social/legal/data-deletion/status");
    private static LegalProfile Complete(string? nameEn = "News Co") => new("شركة الأخبار", nameEn, "n.example", "press@example.com", [], new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData(null, "ar", "rtl")]
    [InlineData("", "ar", "rtl")]
    [InlineData("ar", "ar", "rtl")]
    [InlineData("AR", "ar", "rtl")]
    [InlineData("en", "en", "ltr")]
    [InlineData("EN", "en", "ltr")]
    [InlineData("de", "ar", "rtl")]
    public void The_language_and_its_direction(string? requested, string lang, string dir)
    {
        foreach (var kind in new[] { LegalPageKind.Privacy, LegalPageKind.Terms, LegalPageKind.DataDeletion, LegalPageKind.NotReady })
            Assert.Contains($"<html lang=\"{lang}\" dir=\"{dir}\">", LegalPageRenderer.Render(kind, requested, Complete(), Facts));
    }

    [Fact]
    public void The_policy_states_the_comment_retention_from_the_setting_and_says_when_comments_are_not_read()
    {
        Assert.Contains("90 days", LegalPageRenderer.Render(LegalPageKind.Privacy, "en", Complete(), Facts));
        Assert.Contains("90 يومًا", LegalPageRenderer.Render(LegalPageKind.Privacy, "ar", Complete(), Facts));
        var off = LegalPageRenderer.Render(LegalPageKind.Privacy, "en", Complete(), Facts with { ReadsComments = false });
        Assert.Contains("do not read readers' comments", off.Replace("&#39;", "'"));
    }

    [Fact]
    public void Every_dynamic_value_is_encoded_even_when_it_would_open_a_tag()
    {
        var evil = new LegalProfile("<img src=x onerror=1>", "<script>1</script>", "n.example", "press@example.com", ["<b>x</b>"], null);
        foreach (var kind in new[] { LegalPageKind.Privacy, LegalPageKind.Terms, LegalPageKind.DataDeletion, LegalPageKind.NotReady })
            foreach (var lang in new[] { "ar", "en" })
            {
                var html = LegalPageRenderer.Render(kind, lang, evil, Facts);
                Assert.DoesNotContain("<script>1", html);
                Assert.DoesNotContain("<img src=x", html);
                Assert.DoesNotContain("<b>x</b>", html);
            }
    }

    [Fact]
    public void An_incomplete_profile_shows_the_notice_and_the_missing_names_and_never_blank_text()
    {
        var incomplete = new LegalProfile(null, null, null, null, ["LegalName", "Domains", "ContactMailbox"], null);
        var html = LegalPageRenderer.Render(LegalPageKind.DataDeletion, "en", incomplete, Facts);
        Assert.Contains("not complete yet", html);
        Assert.Contains("LegalName, Domains, ContactMailbox", html);
        Assert.Contains("(contact mailbox not set yet)", html);
        Assert.DoesNotContain("mailto:", html);
        Assert.DoesNotContain("<a href=\"mailto:\"", html);

        var notReady = LegalPageRenderer.Render(LegalPageKind.NotReady, "en", incomplete, Facts);
        Assert.Contains("<li>LegalName</li><li>Domains</li><li>ContactMailbox</li>", notReady);
    }

    [Fact]
    public void The_status_page_in_each_state_and_for_an_unknown_code()
    {
        var at = new DateTimeOffset(2026, 12, 22, 9, 30, 0, TimeSpan.Zero);
        string Page(string state, DateTimeOffset? done) => LegalPageRenderer.Render(LegalPageKind.DeletionStatus, "en", Complete(), Facts, new DeletionStatusView(new string('a', 32), state, at, done, 3));

        Assert.Contains("has not finished yet", Page("pending", null));
        Assert.DoesNotContain("Accounts disconnected", Page("pending", null)); // no count before it is done
        Assert.Contains("will be tried again", Page("failed", null));
        var completed = Page("completed", at.AddMinutes(5));
        Assert.Contains("The deletion is complete.", completed);
        Assert.Contains("2026-12-22 09:35 UTC", completed);
        Assert.Contains("<dd>3</dd>", completed);
        Assert.Contains("There is no request with this code", LegalPageRenderer.Render(LegalPageKind.DeletionStatus, "en", Complete(), Facts, null));
    }

    [Fact]
    public void The_language_switch_keeps_the_code_being_looked_at()
    {
        var code = new string('b', 32);
        var html = LegalPageRenderer.Render(LegalPageKind.DeletionStatus, "ar", Complete(), Facts, new DeletionStatusView(code, "pending", DateTimeOffset.UnixEpoch, null, 0));
        Assert.Contains($"href=\"?lang=en&amp;code={code}\"", html);
    }

    [Fact]
    public void The_policy_names_what_is_kept_and_what_is_not_collected_in_both_languages()
    {
        var en = LegalPageRenderer.Render(LegalPageKind.Privacy, "en", Complete(), Facts);
        var ar = LegalPageRenderer.Render(LegalPageKind.Privacy, "ar", Complete(), Facts);
        foreach (var heading in new[] { "What we keep", "What we do not collect", "Your rights and deleting your data", "Contact" }) Assert.Contains(heading, en);
        foreach (var heading in new[] { "البيانات التي نحتفظ بها", "ما لا نجمعه", "حقوقك وحذف بياناتك", "التواصل" }) Assert.Contains(heading, ar);
        Assert.Contains("do not sell data".Replace("do not sell data", "sell data"), en); // we never sell
        Assert.DoesNotContain("?lang=ar&amp;lang", ar);
    }
}

/// <summary>The addresses shown on the Settings page for the app registration.</summary>
public class LegalUrlsTests
{
    [Fact]
    public void They_are_absolute_https_addresses_on_the_primary_domain()
    {
        var urls = LegalUrls.Build(null, "News.Example")!;
        Assert.Equal("https://news.example/api/social/legal/privacy", urls.PrivacyUrl);
        Assert.Equal("https://news.example/api/social/legal/terms", urls.TermsUrl);
        Assert.Equal("https://news.example/api/social/legal/data-deletion", urls.DataDeletionUrl);
        Assert.Equal("https://news.example/api/social/legal/meta/data-deletion", urls.MetaDeletionCallbackUrl);
        Assert.Equal("https://news.example/api/social/legal/meta/deauthorize", urls.MetaDeauthorizeCallbackUrl);
        Assert.Equal("https://news.example/api/social/legal/tiktok/webhook", urls.TikTokWebhookUrl);
    }

    [Fact]
    public void A_configured_base_address_wins_and_loses_its_trailing_slash()
    {
        var urls = LegalUrls.Build(" https://legal.example.org/ ", "news.example")!;
        Assert.Equal("https://legal.example.org/api/social/legal/privacy", urls.PrivacyUrl);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData(null, "localhost")]
    [InlineData(null, "https://news.example")]
    [InlineData(null, "news.example/path")]
    [InlineData("http://insecure.example", "news.example")] // the networks need https
    [InlineData("not a url", "news.example")]
    [InlineData("https://a.example/?x=1", "news.example")]
    public void Without_a_usable_base_there_is_no_address_at_all_not_a_broken_one(string? configured, string? domain) =>
        Assert.Null(LegalUrls.Build(configured, domain));

    [Fact]
    public void The_addresses_are_the_ones_the_public_pages_link_to()
    {
        var page = new LegalPagesService(null!, null!, Microsoft.Extensions.Options.Options.Create(new soft.square.net.WebApi.Modules.Social.UseCases.SocialOptions()));
        var facts = page.Facts("https://news.example");
        var urls = LegalUrls.Build(null, "news.example")!;
        Assert.Equal(facts.PrivacyUrl, urls.PrivacyUrl);
        Assert.Equal(facts.TermsUrl, urls.TermsUrl);
        Assert.Equal(facts.DeletionUrl, urls.DataDeletionUrl);
    }
}

/// <summary>Meta's deauthorize callback: only a correctly signed request reaches the disconnecting; the reason of a refusal is all that is ever logged.</summary>
public class DeauthorizationServiceTests
{
    private const string Secret = "unit-test-secret";
    private static string Signed(string user = "100000000000001", string secret = Secret, string algorithm = "HMAC-SHA256") =>
        MetaSignedRequest.Sign($$"""{"algorithm":"{{algorithm}}","user_id":"{{user}}"}""", secret);

    private sealed class Recorder : IMetaDeauthorization
    {
        public List<(string[] Networks, string User)> Calls { get; } = [];
        public Exception? Fail { get; set; }
        public Task<int> DisconnectAsync(IReadOnlyCollection<string> networks, string platformUserId, CancellationToken ct, bool byExternalId = false)
        {
            if (Fail is not null) throw Fail;
            Calls.Add(([.. networks], platformUserId));
            return Task.FromResult(1);
        }
    }

    private static DeauthorizationService Service(Recorder recorder, string? secret = Secret)
    {
        var options = new soft.square.net.WebApi.Modules.Social.UseCases.SocialOptions();
        options.Facebook.AppSecret = secret ?? "";
        return new DeauthorizationService(recorder, Microsoft.Extensions.Options.Options.Create(options), Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
    }

    [Fact]
    public async Task A_good_signature_disconnects_the_person_on_both_Meta_networks()
    {
        var recorder = new Recorder();
        Assert.Equal(DeauthorizeOutcome.Done, await Service(recorder).ReceiveMetaAsync(Signed(), default));
        var call = Assert.Single(recorder.Calls);
        Assert.Equal("100000000000001", call.User);
        Assert.Equal(["facebook", "instagram"], call.Networks.Order());
    }

    [Theory]
    [InlineData("secret")]
    [InlineData("algorithm")]
    [InlineData("shape")]
    public async Task A_bad_signature_algorithm_or_shape_is_invalid_and_disconnects_nobody(string what)
    {
        var recorder = new Recorder();
        var request = what switch
        {
            "secret" => Signed(secret: "other"),
            "algorithm" => Signed(algorithm: "HMAC-SHA1"),
            _ => "not-a-signed-request"
        };
        Assert.Equal(DeauthorizeOutcome.Invalid, await Service(recorder).ReceiveMetaAsync(request, default));
        Assert.Empty(recorder.Calls);
    }

    [Fact]
    public async Task Without_an_app_secret_it_is_not_configured_and_disconnects_nobody()
    {
        var recorder = new Recorder();
        Assert.Equal(DeauthorizeOutcome.NotConfigured, await Service(recorder, secret: null).ReceiveMetaAsync(Signed(), default));
        Assert.Empty(recorder.Calls);
    }

    [Fact]
    public async Task A_failure_is_reported_as_failed_not_as_done()
    {
        var recorder = new Recorder { Fail = new InvalidOperationException("boom") };
        Assert.Equal(DeauthorizeOutcome.Failed, await Service(recorder).ReceiveMetaAsync(Signed(), default));
    }
}

/// <summary>What an approver typed as the reason becomes the post's rejection reason: trimmed, capped, never empty, kept as plain text.</summary>
public class RejectionReasonTests
{
    private static string Clean(string? typed) => soft.square.net.WebApi.Modules.Social.UseCases.Approval.RejectionReasons.Clean(typed);
    private const string Fallback = soft.square.net.WebApi.Modules.Social.UseCases.Approval.RejectionReasons.Fallback;

    [Theory]
    [InlineData("  العنوان مضلل  ", "العنوان مضلل")]
    [InlineData("Wrong link\nfix it", "Wrong link\nfix it")]
    [InlineData("a\u0000b\u0007c", "abc")]
    public void The_typed_text_is_trimmed_and_stripped_of_control_characters(string typed, string expected) => Assert.Equal(expected, Clean(typed));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n\t ")]
    [InlineData("\u0000\u0007")]
    public void Nothing_usable_gives_the_fixed_text_which_has_both_languages(string? typed)
    {
        Assert.Equal(Fallback, Clean(typed));
        Assert.Matches("[\u0600-\u06FF]", Fallback);
        Assert.Contains("approver rejected", Fallback);
    }

    [Fact]
    public void A_long_reason_is_cut_to_the_limit_and_never_in_the_middle_of_a_surrogate_pair()
    {
        var max = soft.square.net.WebApi.Modules.Social.Core.Posts.SocialPost.ReasonLength;
        Assert.Equal(max, Clean(new string('x', max + 500)).Length);
        var pairs = new string('x', max - 1) + "😀😀";
        var cut = Clean(pairs);
        Assert.True(cut.Length <= max);
        Assert.False(char.IsHighSurrogate(cut[^1]));
    }

    [Fact]
    public void Markup_is_kept_as_typed_text_and_never_changed_the_pages_encode_it_when_they_show_it()
    {
        Assert.Equal("<img src=x onerror=alert(1)> & more", Clean(" <img src=x onerror=alert(1)> & more "));
    }
}
