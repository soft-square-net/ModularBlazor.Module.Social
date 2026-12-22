using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Legal;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;
using soft.square.net.WebApi.Modules.Social.UseCases.Settings;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Legal;

/// <summary>
/// Keeps the copy of the organisation's public details that the anonymous legal pages are drawn from. A signed-in visit (Accounts, Settings, the
/// Connect gate) refreshes it from Organization; a reading that failed (Organization not reachable) never replaces a good copy.
/// </summary>
public sealed class LegalSnapshots(IRepository<LegalSnapshot> snapshots, TimeProvider clock, ILoggerFactory loggers)
{
    private readonly ILogger _log = loggers.CreateLogger("soft.square.net.WebApi.Modules.Social.UseCases.Legal");

    /// <summary>A failure here must never fail the page that asked: the copy is only a convenience for the public pages.</summary>
    public async Task RefreshAsync(LegalEntityStatus status, CancellationToken ct)
    {
        if (status.MissingFields.Contains(OrganizationUnavailable, StringComparer.Ordinal)) return; // Organization could not be read: keep what we have
        try
        {
            var missing = status.MissingForPlatformApps;
            var current = await snapshots.FirstOrDefaultAsync(new LegalSnapshotSpec(), ct);
            if (current is null) await snapshots.AddAsync(LegalSnapshot.Create(status.LegalNameAr, status.LegalNameEn, status.PrimaryDomain, missing, clock.GetUtcNow()), ct);
            else if (current.Set(status.LegalNameAr, status.LegalNameEn, status.PrimaryDomain, missing, clock.GetUtcNow())) await snapshots.UpdateAsync(current, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.LogWarning("The legal pages' copy of the organisation details could not be saved: {Error}", e.GetType().Name);
        }
    }

    /// <summary>What Organization answers when it cannot be read (the Connect gate's own marker; see <c>OrganizationLegalEntityStatusReader.Unavailable</c>).</summary>
    public const string OrganizationUnavailable = "Organization";
}

/// <summary>The public pages: privacy policy, terms of service, data deletion and its status. Anonymous, Arabic by default, English on request.</summary>
public sealed class LegalPagesService(IReadRepository<LegalSnapshot> snapshots, PlatformApps apps, IOptions<SocialOptions> options)
{
    public const string Prefix = "legal";

    public async Task<LegalProfile> ProfileAsync(CancellationToken ct)
    {
        var snapshot = await snapshots.FirstOrDefaultAsync(new LegalSnapshotSpec(), ct);
        var mailbox = (await apps.GetAsync(ct))?.ContactMailbox;
        var missing = new List<string>();
        if (snapshot is null) missing.Add("Organization"); // nobody has opened the Accounts or Settings page yet: nothing to show
        else
        {
            missing.AddRange(snapshot.MissingFields);
            if (snapshot.LegalNameAr is null || snapshot.LegalNameEn is null) AddOnce(missing, "LegalName");
            if (snapshot.PrimaryDomain is null) AddOnce(missing, "Domains");
        }
        if (!MailboxRules.IsValid(mailbox)) missing.Add("ContactMailbox");
        return new LegalProfile(snapshot?.LegalNameAr, snapshot?.LegalNameEn, snapshot?.PrimaryDomain, MailboxRules.IsValid(mailbox) ? mailbox : null, missing, snapshot?.RefreshedAt);

        static void AddOnce(List<string> list, string item) { if (!list.Contains(item, StringComparer.OrdinalIgnoreCase)) list.Add(item); }
    }

    /// <summary>The base of the pages' addresses: the configured one, else https and the organisation's primary domain, else the address the request came to.</summary>
    public string BaseUrl(LegalProfile profile, string? requestOrigin)
    {
        var configured = options.Value.Legal.BaseUrl?.Trim().TrimEnd('/');
        if (!string.IsNullOrEmpty(configured)) return configured;
        if (profile.Domain is { } domain) return "https://" + domain;
        return requestOrigin?.TrimEnd('/') ?? "";
    }

    public LegalFacts Facts(string baseUrl)
    {
        var root = baseUrl + "/api/social/" + Prefix;
        var stats = options.Value.Stats;
        return new LegalFacts(stats.CommentRetentionDays, stats.ReadComments, root + "/privacy", root + "/terms", root + "/data-deletion", root + "/data-deletion/status");
    }

    /// <summary>Privacy and terms say nothing until the organisation's details are complete (503 and a plain notice); the deletion pages always work.</summary>
    public async Task<LegalPageResult> PageAsync(LegalPageKind kind, string? lang, string? requestOrigin, CancellationToken ct)
    {
        var profile = await ProfileAsync(ct);
        var facts = Facts(BaseUrl(profile, requestOrigin));
        if (kind is LegalPageKind.Privacy or LegalPageKind.Terms && !profile.Complete)
            return new LegalPageResult(503, LegalPageRenderer.Render(LegalPageKind.NotReady, lang, profile, facts));
        return new LegalPageResult(200, LegalPageRenderer.Render(kind, lang, profile, facts));
    }
}

public sealed record LegalPageResult(int StatusCode, string Html);
