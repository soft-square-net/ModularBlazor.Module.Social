using soft.square.net.WebApi.Contracts.Tenancy;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Ports;

/// <summary>A published story, as readers get it (Content's public read; nothing of a draft).</summary>
/// <param name="Revision">When the live version was published (unix seconds): changes with every new live version, so the idempotency key is per version.</param>
/// <param name="Path">The story's site path in <see cref="Culture"/> (canonical, else the permalink).</param>
public sealed record PublishedStory(string PublicId, string Title, string Revision, string Culture, IReadOnlyList<string> Languages, string Path, string? ImageUrl);

/// <summary>Reads a story through Content's public API (<c>GET /api/content/public/{publicId}?culture=</c>).</summary>
public interface IPublishedStorySource
{
    /// <summary>The story, or null when it is not published (404, 410).</summary>
    Task<PublishedStory?> GetAsync(string publicId, string? culture, CancellationToken ct);
}

/// <summary>
/// What Social needs of the tenant's legal entity (kept in Module.Organization), read-only. <b>Assumed shape</b>: Organization's
/// real contract is being added by another session; align this one (and the stub) with it when it lands.
/// </summary>
public interface ILegalEntityReader
{
    Task<LegalEntityStatus> GetStatusAsync(CancellationToken ct);
}

/// <param name="PrimaryDomain">The owning organization's domain flagged Primary (a domains list in Organization's contract); the platform-level privacy, terms and data-deletion pages are hosted on it.</param>
/// <param name="IsComplete">The fields the networks' reviews need are filled in (the Connect buttons are gated by it).</param>
/// <param name="MissingFields">Keys of what is missing: <c>legalName</c>, <c>registrationNumber</c>, <c>taxId</c>, <c>country</c>, <c>address</c>,
/// <c>domain</c>, <c>primaryDomain</c>, <c>responsiblePerson</c>, <c>contactMailbox</c>, <c>privacyPolicyUrl</c>, <c>termsUrl</c>, <c>dataDeletionUrl</c>.</param>
public sealed record LegalEntityStatus(bool IsComplete, IReadOnlyList<string> MissingFields, string? LegalNameAr = null, string? LegalNameEn = null,
    string? ContactMailbox = null, string? PrivacyPolicyUrl = null, string? TermsUrl = null, string? DataDeletionUrl = null,
    string? PrimaryDomain = null);

/// <summary>The Facebook sign-in's three calls (Infrastructure implements them over the Graph API).</summary>
public interface IFacebookOAuth
{
    string BuildAuthorizeUrl(string state, string codeChallenge);
    /// <summary>Exchanges the code (with the PKCE verifier) for a long-lived user token.</summary>
    Task<NetworkOutcome<string>> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct);
    /// <summary>The Pages the user manages, with their own tokens (kept on the server).</summary>
    Task<NetworkOutcome<IReadOnlyList<FacebookPage>>> ListPagesAsync(string userToken, CancellationToken ct);
}

public sealed record FacebookPage(string Id, string Name, string AccessToken);

/// <summary>
/// The tenant's secrets: tokens go through the platform's <see cref="ISecretVault"/> (protected for this tenant, purpose and
/// subject), and only the returned reference is saved. Write-only: <see cref="RevealAsync"/> is for the one network call.
/// </summary>
public sealed class SocialSecrets(ISecretVault vault, ITenantContext tenant)
{
    public const string TokenPurpose = "soft.square.net.Social.AccountTokens.v1";
    public const string OAuthPurpose = "soft.square.net.Social.OAuthState.v1";

    private SecretScope Scope(string purpose, Guid subject) =>
        new(purpose, tenant.Tenant?.Id ?? throw new InvalidOperationException("No tenant."), subject.ToString("N"));

    public Task<string> StoreTokenAsync(Guid accountId, string token, CancellationToken ct) => vault.StoreAsync(Scope(TokenPurpose, accountId), token, ct);
    public Task<string> RevealTokenAsync(Guid accountId, string reference, CancellationToken ct) => vault.RevealAsync(Scope(TokenPurpose, accountId), reference, ct);
    public Task ForgetTokenAsync(Guid accountId, string reference, CancellationToken ct) => vault.DeleteAsync(Scope(TokenPurpose, accountId), reference, ct);

    public Task<string> StoreOAuthAsync(Guid stateId, string secret, CancellationToken ct) => vault.StoreAsync(Scope(OAuthPurpose, stateId), secret, ct);
    public Task<string> RevealOAuthAsync(Guid stateId, string reference, CancellationToken ct) => vault.RevealAsync(Scope(OAuthPurpose, stateId), reference, ct);
    public Task ForgetOAuthAsync(Guid stateId, string reference, CancellationToken ct) => vault.DeleteAsync(Scope(OAuthPurpose, stateId), reference, ct);
}

/// <summary>Appends to the audit trail (in the caller's save).</summary>
public sealed class AuditTrail(IRepository<Core.Audit.AuditEntry> entries, IAccessScopes access, TimeProvider clock)
{
    public Task RecordAsync(string action, Guid? accountId, Guid? postId, string? detail, CancellationToken ct)
    {
        var entry = Core.Audit.AuditEntry.Record(action, access.UserId ?? "system", access.ActorId, accountId, postId, detail, clock.GetUtcNow());
        return entries.AddAsync(entry, ct);
    }
}

/// <summary>Messages that must never carry a secret: replaces every occurrence of each secret in the text.</summary>
public static class Redact
{
    public const string Mask = "***";

    public static string Secrets(string? text, params string?[] secrets)
    {
        if (string.IsNullOrEmpty(text)) return "";
        foreach (var secret in secrets)
            if (!string.IsNullOrEmpty(secret)) text = text.Replace(secret, Mask, StringComparison.Ordinal);
        return text;
    }
}
