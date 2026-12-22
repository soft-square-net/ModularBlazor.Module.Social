namespace soft.square.net.WebApi.Modules.Social.Core.Accounts;

/// <summary>
/// A token that is still to be revoked at its network after its account was disconnected here. The account is disconnected and its token reference dropped at once
/// (the local delete never waits for the network); the token itself stays in the vault under <see cref="SecretRef"/> only until the network has revoked it, or
/// until <see cref="MaxAttempts"/> tries have failed, when it is forgotten anyway. The row holds a reference, never the token, and no person's name or id.
/// </summary>
public sealed class PendingRevocation : AggregateRoot<Guid>, ITenantOwned
{
    public const int MaxAttempts = 6;
    public const int ErrorLength = 200;
    public const int NetworkLength = 20;

    private PendingRevocation() { } // EF Core

    public string TenantId { get; set; } = "";
    public Guid AccountId { get; private set; }
    public string Network { get; private set; } = "";
    /// <summary>The vault reference of the token (the vault's own scope is the account).</summary>
    public string SecretRef { get; private set; } = "";
    /// <summary>Whether the token was issued by the tenant's own app (its credentials revoke it).</summary>
    public bool OwnApp { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset NextAttemptAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public string? LastError { get; private set; }
    public int Version { get; private set; }

    public static PendingRevocation Queue(Guid accountId, string network, string secretRef, bool ownApp, string? firstError, DateTimeOffset now) =>
        new() { Id = Guid.NewGuid(), AccountId = accountId, Network = network, SecretRef = secretRef, OwnApp = ownApp, Attempts = 1, CreatedAt = now, NextAttemptAt = now + Backoff(1), LastError = Clip(firstError) };

    /// <summary>15 minutes, doubling each time, at most a day.</summary>
    public static TimeSpan Backoff(int attempts) => TimeSpan.FromMinutes(Math.Min(24 * 60, 15 * Math.Pow(2, Math.Max(0, attempts - 1))));

    /// <summary>Records a failed try; true when that was the last one allowed.</summary>
    public bool Failed(string? error, DateTimeOffset now)
    {
        Attempts++; Version++;
        LastError = Clip(error);
        NextAttemptAt = now + Backoff(Attempts);
        return Attempts >= MaxAttempts;
    }

    private static string? Clip(string? text) => text is null ? null : text.Length <= ErrorLength ? text : text[..ErrorLength];
}

public sealed class DueRevocationsSpec : Specification<PendingRevocation>
{
    public DueRevocationsSpec(DateTimeOffset now, int take) => Query.Where(r => r.NextAttemptAt <= now).OrderBy(r => r.NextAttemptAt).Take(take);
}
