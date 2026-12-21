using System.Net.Mail;

namespace soft.square.net.WebApi.Modules.Social.Core;

/// <summary>
/// The platform apps' settings kept by this module (the Settings page): today the contact mailbox the Meta and Google
/// reviewers write to. One row per tenant (the tenant that owns the platform apps). It is separate from the legal-entity data,
/// which comes from Organization.
/// </summary>
public sealed class PlatformSettings : AggregateRoot<Guid>, ITenantOwned
{
    public const int MailboxLength = 254;

    private PlatformSettings() { } // EF Core

    public string TenantId { get; set; } = "";
    public string? ContactMailbox { get; private set; }
    public string UpdatedBy { get; private set; } = "";
    public DateTimeOffset UpdatedAt { get; private set; }

    public static PlatformSettings Create(string mailbox, string by, DateTimeOffset now) =>
        new() { Id = Guid.NewGuid(), ContactMailbox = mailbox, UpdatedBy = by, UpdatedAt = now };

    public void SetContactMailbox(string mailbox, string by, DateTimeOffset now)
    {
        ContactMailbox = mailbox;
        UpdatedBy = by;
        UpdatedAt = now;
    }
}

public sealed class PlatformSettingsSpec : SingleResultSpecification<PlatformSettings>
{
    public PlatformSettingsSpec() { }
}

public static class MailboxRules
{
    /// <summary>A plain address (name@domain.tld): no display name, no list, no spaces, a dot in the domain.</summary>
    public static bool IsValid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > PlatformSettings.MailboxLength || value.Any(char.IsWhiteSpace)) return false;
        if (!MailAddress.TryCreate(value, out var address) || address.Address != value || address.User.Length == 0) return false;
        var dot = address.Host.IndexOf('.');
        return dot > 0 && dot < address.Host.Length - 1 && !address.Host.Contains("..", StringComparison.Ordinal);
    }
}
