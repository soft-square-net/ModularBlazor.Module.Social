using System.Reflection;
using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Approval;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Stats;
using soft.square.net.WebApi.Modules.Social.Core.Rules;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data;

/// <summary>
/// The module's tenant data: schema "social" in each tenant's database (table prefix on engines without schemas).
/// The platform's <see cref="TenantDbContext"/> adds the tenant filter on every <c>ITenantOwned</c> entity, stamps the
/// tenant on save and dispatches domain events. The entity mappings are the <c>IEntityTypeConfiguration</c> classes in
/// <c>Data/Config</c>; the migrations, one set per engine, are in <c>Data/Migrations/&lt;Provider&gt;</c>.
/// </summary>
public sealed class SocialDbContext(DbContextOptions<SocialDbContext> options, ITenantContext tenant) : TenantDbContext(options, tenant)
{
    protected override string Schema => "social";

    // The module subscribes to Content's events (inbox) and announces workflow events (outbox).
    protected override bool UsesIntegrationEvents => true;

    public DbSet<SocialAccount> Accounts => Set<SocialAccount>();
    public DbSet<SocialPost> Posts => Set<SocialPost>();
    public DbSet<PostVideo> Videos => Set<PostVideo>();
    public DbSet<SocialMetric> Metrics => Set<SocialMetric>();
    public DbSet<SocialComment> Comments => Set<SocialComment>();
    public DbSet<ApiUsage> ApiUsages => Set<ApiUsage>();
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();
    public DbSet<OAuthState> OAuthStates => Set<OAuthState>();
    public DbSet<AppliedCommand> AppliedCommands => Set<AppliedCommand>();
    public DbSet<SocialRule> Rules => Set<SocialRule>();
    public DbSet<TenantApp> TenantApps => Set<TenantApp>();
    public DbSet<PlatformSettings> Settings => Set<PlatformSettings>();
    public DbSet<DataDeletionRequest> DeletionRequests => Set<DataDeletionRequest>();
    public DbSet<PendingRevocation> PendingRevocations => Set<PendingRevocation>();
    public DbSet<Core.Legal.LegalSnapshot> LegalSnapshots => Set<Core.Legal.LegalSnapshot>();

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());

        // SQLite (the tests' in-memory database) cannot sort DateTimeOffset; stored as UTC ticks it can. The other engines keep
        // their own column types, so the migrations are not affected.
        if (Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
            foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(t => t.GetProperties())
                         .Where(p => p.ClrType == typeof(DateTimeOffset) || p.ClrType == typeof(DateTimeOffset?)).ToList())
                property.SetValueConverter(property.ClrType == typeof(DateTimeOffset)
                    ? new Microsoft.EntityFrameworkCore.Storage.ValueConversion.DateTimeOffsetToBinaryConverter()
                    : new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTimeOffset?, long?>(
                        v => v == null ? null : v.Value.UtcTicks, v => v == null ? null : new DateTimeOffset(v.Value, TimeSpan.Zero)));
    }
}
