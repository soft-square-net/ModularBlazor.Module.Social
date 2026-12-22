namespace soft.square.net.WebApi.Modules.Social.Core.Legal;

/// <summary>
/// What the public legal pages say about the organisation that runs the platform apps: its legal names, the primary domain and what is
/// still missing. Organization answers only a signed-in caller, and the pages are anonymous, so a signed-in visit to the Accounts or Settings page
/// copies these <em>public</em> details here, and the pages are drawn from the copy. One row per tenant. It holds no tax id, address, signer or
/// person; the contact mailbox is Social's own setting (<see cref="PlatformSettings"/>).
/// </summary>
public sealed class LegalSnapshot : AggregateRoot<Guid>, ITenantOwned
{
    public const int NameLength = 300;
    public const int DomainLength = 253;
    public const int MissingLength = 500;

    private LegalSnapshot() { } // EF Core

    public string TenantId { get; set; } = "";
    public string? LegalNameAr { get; private set; }
    public string? LegalNameEn { get; private set; }
    /// <summary>The organisation's primary domain (host name only).</summary>
    public string? PrimaryDomain { get; private set; }
    /// <summary>What Organization still lacks for the platform apps, comma separated; empty when complete.</summary>
    public string Missing { get; private set; } = "";
    public DateTimeOffset RefreshedAt { get; private set; }

    public IReadOnlyList<string> MissingFields => Missing.Length == 0 ? [] : Missing.Split(',', StringSplitOptions.RemoveEmptyEntries);

    public static LegalSnapshot Create(string? nameAr, string? nameEn, string? primaryDomain, IEnumerable<string> missing, DateTimeOffset now)
    {
        var snapshot = new LegalSnapshot { Id = Guid.NewGuid() };
        snapshot.Set(nameAr, nameEn, primaryDomain, missing, now);
        return snapshot;
    }

    /// <summary>Returns whether anything changed (the time moves only then).</summary>
    public bool Set(string? nameAr, string? nameEn, string? primaryDomain, IEnumerable<string> missing, DateTimeOffset now)
    {
        var list = string.Join(',', missing.Select(m => m.Trim()).Where(m => m.Length > 0 && !m.Contains(',')));
        var next = (Clip(nameAr, NameLength), Clip(nameEn, NameLength), Domain(primaryDomain), list.Length <= MissingLength ? list : list[..MissingLength]);
        if (next == (LegalNameAr, LegalNameEn, PrimaryDomain, Missing)) return false;
        (LegalNameAr, LegalNameEn, PrimaryDomain, Missing) = next;
        RefreshedAt = now;
        return true;
    }

    /// <summary>A host name only: no scheme, path, port or spaces; anything else is dropped (the pages then say the domain is missing).</summary>
    public static string? Domain(string? value)
    {
        var text = value?.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(text) || text.Length > DomainLength) return null;
        if (text.Contains("://", StringComparison.Ordinal)) return null;
        return text.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') && text.Contains('.') && !text.StartsWith('.') && !text.EndsWith('.') && !text.Contains("..", StringComparison.Ordinal)
            ? text.ToLowerInvariant() : null;
    }

    private static string? Clip(string? text, int max)
    {
        var t = text?.Trim();
        return string.IsNullOrEmpty(t) ? null : t.Length <= max ? t : t[..max];
    }
}

public sealed class LegalSnapshotSpec : SingleResultSpecification<LegalSnapshot>
{
    public LegalSnapshotSpec() { }
}
