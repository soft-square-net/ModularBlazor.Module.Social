using System.Reflection;
using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;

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

    public DbSet<SocialAccount> Accounts => Set<SocialAccount>();
    public DbSet<SocialPost> Posts => Set<SocialPost>();
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();
    public DbSet<OAuthState> OAuthStates => Set<OAuthState>();
    public DbSet<PlatformSettings> Settings => Set<PlatformSettings>();

    protected override void ConfigureModel(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());
}
