using Microsoft.Extensions.Options;
using NSubstitute;
using soft.square.net.WebApi.Contracts.Security;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Rules;
using soft.square.net.WebApi.Modules.Social.UseCases.Approval;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Contracts.Workflows;
using soft.square.net.WebApi.Modules.Social.UseCases.Events;
using soft.square.net.WebApi.Modules.Social.UseCases.Rules;
using soft.square.net.WebApi.Modules.Social.UseCases.Scheduling;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Approval;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Data;
using soft.square.net.WebApi.Modules.Social.IntegrationTests.Data;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Networks;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;
using soft.square.net.WebApi.Modules.Social.UseCases.Posts;
using soft.square.net.WebApi.Modules.Social.UseCases.Settings;

namespace soft.square.net.WebApi.Modules.Social.IntegrationTests;

public sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; private set; } = now;
    public TestClock() : this(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero)) { }
    public void Advance(TimeSpan by) => Now += by;
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>An in-memory vault: the reference it returns has nothing of the secret in it.</summary>
public sealed class FakeVault : ISecretVault
{
    private readonly Dictionary<string, string> _items = [];
    public int Count => _items.Count;
    public Task<string> StoreAsync(SecretScope scope, string secret, CancellationToken ct)
    {
        var reference = "vault:" + Guid.NewGuid().ToString("N");
        _items[reference] = secret;
        return Task.FromResult(reference);
    }
    public Task<string> RevealAsync(SecretScope scope, string reference, CancellationToken ct) => Task.FromResult(_items[reference]);
    public Task DeleteAsync(SecretScope scope, string reference, CancellationToken ct) { _items.Remove(reference); return Task.CompletedTask; }
    public bool Holds(string reference) => _items.ContainsKey(reference);
}

/// <summary>A provider that counts what it is asked and answers what the test says. It never opens a connection.</summary>
public sealed class FakeNetwork(string key) : ISocialNetwork
{
    public string Key => key;
    public int Connects, Publishes, Deletes;
    public List<PublishRequest> Published { get; } = [];
    public Func<NetworkOutcome<PublishedItem>> OnPublish { get; set; } = () => NetworkOutcome<PublishedItem>.Success(new PublishedItem("ext-1", "https://net.test/ext-1"));
    public Func<ConnectRequest, NetworkOutcome<ConnectedTarget>> OnConnect { get; set; } = r => NetworkOutcome<ConnectedTarget>.Success(new ConnectedTarget(key == "telegram" ? "chan-1" : r.Target, key == "telegram" ? "Newsroom channel" : "Page " + r.Target));
    public int MaxLength { get; set; } = 1000;

    public int Limit(bool withImage) => MaxLength;
    public int Measure(string text, string linkUrl) => text.Length + linkUrl.Length;

    public Task<NetworkOutcome<ConnectedTarget>> ConnectAsync(ConnectRequest request, CancellationToken ct) { Connects++; return Task.FromResult(OnConnect(request)); }
    public Task<NetworkOutcome<PublishedItem>> PublishAsync(PublishRequest request, CancellationToken ct) { Publishes++; Published.Add(request); return Task.FromResult(OnPublish()); }
    public Task<NetworkOutcome<bool>> DeleteAsync(DeleteRequest request, CancellationToken ct) { Deletes++; return Task.FromResult(NetworkOutcome<bool>.Success(true)); }
}

public sealed class FakeStories : IPublishedStorySource
{
    public PublishedStory? Story { get; set; } = new("story1", "عنوان الخبر", "1700000000", "ar", ["ar", "en"], "/ar/story1", "https://news.test/i.jpg");
    public Task<PublishedStory?> GetAsync(string publicId, string? culture, CancellationToken ct) => Task.FromResult(Story);
}

public sealed class FakeLegal : ILegalEntityStatusReader
{
    public bool Complete { get; set; } = true;
    public bool HasSigner { get; set; } = true;
    public Task<LegalEntityStatus> GetStatusAsync(CancellationToken ct) =>
        Task.FromResult(new LegalEntityStatus(Complete, Complete ? [] : ["legalName", "taxId"], PrimaryDomain: "news.example",
            Signer: HasSigner ? new SignerInfo("D. Head", "Head of Development", "رئيس التطوير", "Development", "التطوير", "category") : null,
            PlatformAppsMissing: Complete && HasSigner ? [] : [.. (Complete ? [] : new[] { "LegalName", "TaxId" }), .. (HasSigner ? [] : new[] { "Signer" })]));
}

public sealed class FakeFacebookOAuth : IFacebookOAuth
{
    public List<FacebookPage> Pages { get; set; } = [new("page-1", "Page One", "PAGE-TOKEN-1")];
    public string? LastVerifier;
    public int Exchanges;
    public string BuildAuthorizeUrl(string state, string codeChallenge) => $"https://fb.test/dialog?state={state}&code_challenge={codeChallenge}";
    public Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct)
    {
        Exchanges++; LastVerifier = codeVerifier;
        return Task.FromResult(NetworkOutcome<string>.Success("USER-TOKEN"));
    }
    public Task<NetworkOutcome<IReadOnlyList<FacebookPage>>> ListPagesAsync(string userToken, CancellationToken ct) =>
        Task.FromResult(NetworkOutcome<IReadOnlyList<FacebookPage>>.Success(Pages));
}

/// <summary>The outbox, as far as a test sees it: what the module announced.</summary>
public sealed class FakeEvents : IIntegrationEvents
{
    public List<IntegrationEnvelope> Published { get; } = [];
    public IntegrationEnvelope Publish(string type, object data, string subject, string? unitPath = null, string? orgId = null)
    {
        var envelope = new IntegrationEnvelope(Guid.NewGuid(), type, "acme", subject, DateTimeOffset.UtcNow, "c", "social",
            System.Text.Json.JsonSerializer.SerializeToElement(data, IntegrationEnvelope.JsonOptions), orgId, unitPath);
        Published.Add(envelope);
        return envelope;
    }
}

/// <summary>The module wired by hand over a real (SQLite) database, the platform's repositories and fakes for everything outside.</summary>
public sealed class Harness : IDisposable
{
    public const string Tenant = "acme";
    private readonly SocialDatabase _db = new();

    public SocialDbContext Context { get; }
    public TestClock Clock { get; } = new();
    public FakeVault Vault { get; } = new();
    public FakeNetwork Telegram { get; } = new(SocialNetworkKeys.Telegram);
    public FakeNetwork Facebook { get; } = new(SocialNetworkKeys.Facebook);
    public FakeStories Stories { get; } = new();
    public FakeLegal Legal { get; } = new();
    public FakeFacebookOAuth OAuth { get; } = new();
    public IAccessScopes Access { get; } = Substitute.For<IAccessScopes>();
    public FakeEvents Events { get; } = new();
    public const string Engine = "engine";
    /// <summary>Who holds the approval permission on a record (the platform's own check, as the module sees its answer).</summary>
    public HashSet<string> Approvers { get; } = ["approver-1", "approver-2"];
    public SocialOptions Settings { get; } = new() { SiteBaseUrl = "https://news.test", Facebook = { AppId = "1234", AppSecret = "fake-app-secret", RedirectUri = "https://app.test/social/oauth/facebook" } };

    public EfRepository<SocialDbContext, SocialAccount> Accounts { get; }
    public EfRepository<SocialDbContext, SocialPost> Posts { get; }
    public EfRepository<SocialDbContext, AuditEntry> Audit { get; }
    public EfRepository<SocialDbContext, SocialRule> Rules { get; }
    public EfRepository<SocialDbContext, OAuthState> States { get; }
    public EfRepository<SocialDbContext, soft.square.net.WebApi.Modules.Social.Core.PlatformSettings> SettingsRepo { get; }
    public PlatformApps Apps { get; }
    public SocialSecrets Secrets { get; }
    public SocialNetworks Networks { get; }
    public AuditTrail AuditTrail { get; }
    public AccountConnector Connector { get; }
    private IOptions<SocialOptions> Options => Microsoft.Extensions.Options.Options.Create(Settings);

    public Harness(string user = "user-1")
    {
        Access.UserId.Returns(user);
        Access.ActorId.Returns((string?)null);
        Access.HasPermissionAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);
        Access.HasPermissionAsync(Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(true);
        Access.UserHasPermissionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(call => Approvers.Contains((string)call[0]));
        Identities.ClientIdOf("social").Returns(Engine);
        Context = _db.For(Tenant);
        Accounts = new(Context); Posts = new(Context); Audit = new(Context); Rules = new(Context); States = new(Context); SettingsRepo = new(Context); Apps = new(SettingsRepo);
        var tenant = Substitute.For<ITenantContext>();
        tenant.Tenant.Returns(new TenantInfo(Tenant, Tenant, TenantStatus.Active, [], "", ""));
        Secrets = new SocialSecrets(Vault, tenant);
        Networks = new SocialNetworks([Telegram, Facebook]);
        AuditTrail = new AuditTrail(Audit, Access, Clock);
        Connector = new AccountConnector(Networks, Secrets, Accounts, AuditTrail, Access, Clock, Legal);
    }

    public void SignInAs(string user) => Access.UserId.Returns(user);

    public IWorkflowIdentities Identities { get; } = Substitute.For<IWorkflowIdentities>();
    public soft.square.net.WebApi.Contracts.ModuleManifest Manifest { get; } = new soft.square.net.WebApi.Modules.Social.Web.SocialModule().Manifest;
    public ApprovalSubmitter Submitter => new(Events);
    public AppliedCommandStore Applied => new(Context);
    public PostWorkflowRecords Records => new(Posts, Applied);
    public ApprovalWorkflow Workflow => new(Records, Posts, Applied, AuditTrail, Options, Clock);
    public WorkflowCommandGuard CommandGuard => new(Identities, Access);
    public WorkflowEventGuard EventGuard => new(Identities, Access);
    public WorkflowApproversGuard ApproversGuard => new(Identities, Access);
    public SubmitPostHandler SubmitPost() => new(Guard, Submitter, Posts, AuditTrail);
    /// <summary>The next calls are the workflow engine's: its service identity, not acting as anyone.</summary>
    public void AsEngine() => Access.UserId.Returns(Engine);
    public PostSender Sender => new(Secrets, Accounts, Posts, AuditTrail, Options, Clock);
    public PostNowHandler PostNow() => new(Stories, Networks, Sender, Accounts, Posts, Access, Options, Clock);
    public DraftGuard Guard => new(Posts, Accounts, Networks, Access);
    public StoryEventsService StoryEvents => new(Rules, Accounts, Posts, Networks, Stories, Submitter, AuditTrail, Options, Clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<StoryEventsService>.Instance);
    public ScheduledPostRunner Runner => new(Posts, Accounts, Networks, Sender, Options, Clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<ScheduledPostRunner>.Instance);
    public SendPostHandler SendPost() => new(Guard, Sender, Access);
    public SchedulePostHandler SchedulePost() => new(Guard, Posts, AuditTrail, Access, Clock);
    public CancelPostHandler CancelPost() => new(Guard, Posts, AuditTrail);
    public CreateRuleHandler CreateRule() => new(Rules, Accounts, AuditTrail, Access, Clock);
    public UpdateRuleHandler UpdateRule() => new(Rules, Accounts, AuditTrail, Clock);
    public DeleteRuleHandler DeleteRule() => new(Rules, AuditTrail);
    public DeletePostHandler DeletePost() => new(Posts, Accounts, Networks, Secrets, AuditTrail, Access, Clock);
    public StartFacebookHandler StartFacebook() => new(OAuth, Secrets, States, Connector, Apps, Options, Access, Clock);
    public UpdateSettingsHandler UpdateSettings() => new(SettingsRepo, Apps, Legal, AuditTrail, Access, Clock);
    public GetSettingsHandler GetSettings() => new(Apps, Legal);
    public Task SetMailboxAsync(string mailbox = "press@example.com") => UpdateSettings().Handle(new UpdateSettingsCommand(mailbox), default).AsTask();
    public FacebookPages FacebookPages => new(OAuth, Connector, Secrets, States, Clock);
    public CompleteFacebookHandler CompleteFacebook() => new(OAuth, Secrets, States, FacebookPages, Access, Clock);
    public SelectFacebookPageHandler SelectFacebookPage() => new(Secrets, States, FacebookPages, Access, Clock);
    public DisconnectAccountHandler Disconnect() => new(Accounts, Secrets, AuditTrail, Clock);

    /// <summary>A connected Telegram account, made through the real connector (the token "TG-TOKEN" goes to the vault).</summary>
    public async Task<SocialAccount> ConnectedTelegramAsync(string token = "TG-TOKEN")
    {
        var result = await Connector.ConnectAsync(SocialNetworkKeys.Telegram, token, "@newsroom", default);
        Assert.True(result.IsSuccess);
        return (await Accounts.GetByIdAsync(result.Value.Id))!;
    }

    public void Dispose() { Context.Dispose(); _db.Dispose(); }
}
