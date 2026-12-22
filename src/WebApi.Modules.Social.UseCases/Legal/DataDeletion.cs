using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Stats;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;
using soft.square.net.WebApi.Modules.Social.UseCases.Accounts;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Legal;

/// <summary>What one removal did (counts only).</summary>
public sealed record ErasureResult(int Accounts, int Comments, int Metrics)
{
    public static ErasureResult None { get; } = new(0, 0, 0);
    public ErasureResult Plus(ErasureResult other) => new(Accounts + other.Accounts, Comments + other.Comments, Metrics + other.Metrics);
}

/// <summary>Removes a network user's data in <em>every</em> tenant (the platform's app is shared, so the person may have connected accounts in several). Implemented over the tenant directory.</summary>
public interface IMetaErasure
{
    /// <param name="byExternalId">The id names the account itself (TikTok's open id) and not the person who connected it through Meta's app.</param>
    Task<ErasureResult> EraseAsync(IReadOnlyCollection<string> networks, string platformUserId, CancellationToken ct, bool byExternalId = false);
}

/// <summary>
/// One tenant's part of a removal: the accounts the person connected through the platform's app are disconnected (the token is forgotten in the vault, the
/// person's id is cleared), and the comments and numbers read for their posts are deleted. The posts themselves are the tenant's stories and stay.
/// </summary>
public sealed class TenantErasure(IRepository<SocialAccount> accounts, IRepository<SocialPost> posts, IRepository<SocialComment> comments, IRepository<SocialMetric> metrics,
    Accounts.TokenDisposal tokens, AuditTrail audit, TimeProvider clock)
{
    public async Task<ErasureResult> EraseAsync(IReadOnlyCollection<string> networks, string platformUserId, CancellationToken ct, bool byExternalId = false)
    {
        var found = byExternalId
            ? await accounts.ListAsync(new AccountsOfExternalUserSpec(networks, platformUserId), ct)
            : await accounts.ListAsync(new AccountsOfPlatformUserSpec(networks, platformUserId), ct);
        var result = ErasureResult.None;
        foreach (var account in found)
        {
            var postIds = (await posts.ListAsync(new PostsOfAccountSpec(account.Id), ct)).Select(p => p.Id).ToList();
            var gone = postIds.Count == 0 ? [] : await comments.ListAsync(new CommentsToEraseSpec(postIds), ct);
            if (gone.Count > 0) await comments.DeleteRangeAsync(gone, ct);
            var numbers = postIds.Count == 0 ? [] : await metrics.ListAsync(new MetricsToEraseSpec(postIds), ct);
            if (numbers.Count > 0) await metrics.DeleteRangeAsync(numbers, ct);

            var reference = account.EraseForDeletion(clock.GetUtcNow());
            await accounts.UpdateAsync(account, ct);
            // A person asked for their data to go: the token is revoked at the network too, where it has an endpoint (and queued to be, when that fails).
            await tokens.DisposeAsync(account, reference, revokeAtNetwork: !byExternalId, ct);
            // No name, id or token in the audit: the network and the counts only.
            await audit.RecordAsync(AuditActions.DeletionCompleted, account.Id, null, $"{account.Network}: {gone.Count} comments, {numbers.Count} metrics deleted", ct);
            result = result.Plus(new ErasureResult(1, gone.Count, numbers.Count));
        }
        return result;
    }
}

public enum ReceiveOutcome { Accepted, NotConfigured, Invalid }

/// <param name="Code">The confirmation code the person is given.</param>
/// <param name="StatusUrl">Where the person sees the status (https, on the organisation's primary domain when it is known).</param>
public sealed record DeletionReceipt(string Code, string StatusUrl);

public sealed record DeletionReceived(ReceiveOutcome Outcome, DeletionReceipt? Receipt);

/// <summary>
/// Meta's data-deletion callback and its status page. The callback is signed with the app secret (checked in <see cref="MetaSignedRequest"/>); a valid one
/// is queued as a <see cref="DataDeletionRequest"/> and answered at once with a code, and <see cref="ProcessDueAsync"/> (run by a background service)
/// removes the data in every tenant. The signed request is never logged; the user id is kept only until the removal is done.
/// </summary>
public sealed class DataDeletionService(IRepository<DataDeletionRequest> requests, IOptions<SocialOptions> options, LegalPagesService pages, AuditTrail audit, TimeProvider clock,
    ILoggerFactory loggers)
{
    /// <summary>The networks that sign in through the platform's Meta app: Instagram is Meta's too, so one callback covers both.</summary>
    public static readonly IReadOnlyList<string> MetaNetworks = [SocialNetworkKeys.Facebook, SocialNetworkKeys.Instagram];

    private readonly ILogger _log = loggers.CreateLogger("soft.square.net.WebApi.Modules.Social.UseCases.Legal.DataDeletion");

    public async Task<DeletionReceived> ReceiveMetaAsync(string? signedRequest, string? requestOrigin, CancellationToken ct)
    {
        if (!MetaSignedRequest.TryRead(signedRequest, options.Value.Facebook.AppSecret, out var payload, out var refusal))
        {
            _log.LogWarning("A data-deletion callback was refused: {Reason}", refusal); // the reason only: never the request or the secret
            return new DeletionReceived(refusal == "not-configured" ? ReceiveOutcome.NotConfigured : ReceiveOutcome.Invalid, null);
        }

        var hash = DataDeletionRequest.Hash(SocialNetworkKeys.Facebook, payload!.UserId);
        var open = await requests.FirstOrDefaultAsync(new OpenDeletionOfUserSpec(SocialNetworkKeys.Facebook, hash), ct); // a repeated callback gets the same code
        var request = open;
        if (request is null)
        {
            request = DataDeletionRequest.Receive(Guid.NewGuid(), DataDeletionRequest.NewCode(), SocialNetworkKeys.Facebook, payload.UserId, clock.GetUtcNow());
            await requests.AddAsync(request, ct);
            await audit.RecordAsync(AuditActions.DeletionReceived, null, null, "meta: deletion requested", ct);
        }
        var profile = await pages.ProfileAsync(ct);
        return new DeletionReceived(ReceiveOutcome.Accepted, new DeletionReceipt(request.Code, StatusUrl(pages.BaseUrl(profile, requestOrigin), request.Code)));
    }

    public static string StatusUrl(string baseUrl, string code) => $"{baseUrl}/api/social/{LegalPagesService.Prefix}/data-deletion/status?code={Uri.EscapeDataString(code)}";

    public static bool IsCode(string? code) => code is { Length: DataDeletionRequest.CodeLength } && code.All(Uri.IsHexDigit);

    public async Task<DeletionStatusView?> StatusAsync(string? code, CancellationToken ct)
    {
        if (!IsCode(code)) return null;
        var request = await requests.FirstOrDefaultAsync(new DeletionByCodeSpec(code!.ToLowerInvariant()), ct);
        return request is null ? null
            : new DeletionStatusView(request.Code, request.Status switch { DeletionStatus.Completed => "completed", DeletionStatus.Failed => "failed", _ => "pending" },
                request.RequestedAt, request.CompletedAt, request.AccountsRemoved);
    }

    /// <summary>The page of a status lookup (404 for an unknown code).</summary>
    public async Task<LegalPageResult> StatusPageAsync(string? code, string? lang, string? requestOrigin, CancellationToken ct)
    {
        var status = await StatusAsync(code, ct);
        var profile = await pages.ProfileAsync(ct);
        var facts = pages.Facts(pages.BaseUrl(profile, requestOrigin));
        return new LegalPageResult(status is null ? 404 : 200, LegalPageRenderer.Render(LegalPageKind.DeletionStatus, lang, profile, facts, status, code is { Length: <= 40 } ? code : null));
    }

    /// <summary>Carries out the requests still open (this tenant's), oldest first. Returns how many were completed. One failure is recorded and does not stop the others.</summary>
    public async Task<int> ProcessDueAsync(IMetaErasure erasure, int batch, CancellationToken ct)
    {
        var done = 0;
        foreach (var request in await requests.ListAsync(new DueDeletionsSpec(Math.Clamp(batch, 1, 200)), ct))
        {
            try
            {
                var result = await erasure.EraseAsync(MetaNetworks, request.PlatformUserId ?? "", ct);
                request.Complete(result.Accounts, result.Comments, clock.GetUtcNow());
                await requests.UpdateAsync(request, ct);
                await audit.RecordAsync(AuditActions.DeletionCompleted, null, null, $"meta: {result.Accounts} account(s) disconnected", ct);
                done++;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _log.LogWarning("A data-deletion request could not be completed (attempt {Attempt}): {Error}", request.Attempts + 1, e.GetType().Name);
                request.Fail("The removal failed and will be tried again.");
                await requests.UpdateAsync(request, ct);
            }
        }
        return done;
    }
}
