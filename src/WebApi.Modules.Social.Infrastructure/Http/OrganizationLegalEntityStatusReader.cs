using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.Organization.Contracts;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Http;

/// <summary>
/// Social's view of the tenant's legal entity, read from Module.Organization through its published contract
/// (<see cref="HttpLegalEntityReader"/> over the local read API at <c>Social:ApiBaseUrl</c>/api/organization/, as the caller, with
/// the tenant). <see cref="LegalEntityCompleteness"/> decides what is missing (the page URLs are not required: the platform-level
/// pages are hosted on the primary domain, they are not tenant fields). When Organization is not installed or cannot be read the
/// gate stays closed and says so.
/// </summary>
public sealed class OrganizationLegalEntityStatusReader(SocialGateway gateway, IOptions<SocialOptions> options, ILogger<OrganizationLegalEntityStatusReader> log)
    : ILegalEntityStatusReader
{
    /// <summary>Reported in <see cref="LegalEntityStatus.MissingFields"/> when Organization's record could not be read.</summary>
    public const string Unavailable = "Organization";

    public async Task<LegalEntityStatus> GetStatusAsync(CancellationToken ct)
    {
        try
        {
            var http = gateway.Client();
            http.BaseAddress = new Uri(options.Value.ApiBaseUrl.TrimEnd('/') + "/api/organization/");
            return Map(await new HttpLegalEntityReader(http).GetAsync(ct));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning("The legal entity could not be read from Organization: {Error}", e.GetType().Name);
            return new LegalEntityStatus(false, [Unavailable], PlatformAppsMissing: [Unavailable]);
        }
    }

    /// <summary>Organization's record onto what Social needs. Null (no record for the tenant) is "everything missing".</summary>
    public static LegalEntityStatus Map(soft.square.net.Organization.Contracts.LegalEntityDto? entity)
    {
        var missing = LegalEntityCompleteness.Missing(entity, requirePageUrls: false);
        // The signer is required for the platform apps (Facebook), not for a plain tenant.
        var platformMissing = LegalEntityCompleteness.MissingForPlatformApps(entity, requirePageUrls: false);
        var signer = entity?.Signer is { } g ? new SignerInfo(g.DisplayName, g.PositionTitleEn, g.PositionTitleAr, g.UnitNameEn, g.UnitNameAr, g.UnitRule) : null;
        return new LegalEntityStatus(missing.Count == 0, missing, entity?.LegalNameAr, entity?.LegalNameEn, entity?.ContactEmail,
            entity?.PrivacyPolicyUrl, entity?.TermsUrl, entity?.DataDeletionUrl, entity?.PrimaryDomain, signer, platformMissing);
    }
}
