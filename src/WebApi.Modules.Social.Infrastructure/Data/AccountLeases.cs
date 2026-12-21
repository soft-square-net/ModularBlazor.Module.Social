using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data;

/// <summary>
/// A lease on an account row (two shadow columns), taken with one conditional UPDATE so only one caller wins even across replicas.
/// A lease that is not released (a crash) expires on its own. Ticks are stored as numbers because not every provider compares dates in SQL.
/// </summary>
public sealed class AccountLeases(SocialDbContext db, TimeProvider clock) : IAccountLeases
{
    public const string OwnerColumn = "LeaseOwner";
    public const string UntilColumn = "LeaseUntilTicks";

    public async Task<IAsyncDisposable?> ClaimAsync(SocialAccount account, TimeSpan lease, TimeSpan wait, CancellationToken ct)
    {
        var owner = Guid.NewGuid().ToString("N");
        var give = clock.GetUtcNow().Add(wait);
        while (true)
        {
            var now = clock.GetUtcNow().UtcTicks;
            var until = now + lease.Ticks;
            var taken = await db.Set<SocialAccount>().Where(a => a.Id == account.Id && EF.Property<long>(a, UntilColumn) < now)
                .ExecuteUpdateAsync(s => s.SetProperty(a => EF.Property<string?>(a, OwnerColumn), owner).SetProperty(a => EF.Property<long>(a, UntilColumn), until), ct);
            if (taken == 1)
            {
                await db.Entry(account).ReloadAsync(ct); // another call may have rotated the token while this one waited
                return new Release(db, account.Id, owner);
            }
            if (clock.GetUtcNow() >= give) return null;
            await Task.Delay(200, ct);
        }
    }

    private sealed class Release(SocialDbContext db, Guid id, string owner) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() =>
            await db.Set<SocialAccount>().Where(a => a.Id == id && EF.Property<string?>(a, OwnerColumn) == owner)
                .ExecuteUpdateAsync(s => s.SetProperty(a => EF.Property<long>(a, UntilColumn), 0L));
    }
}

/// <summary>Usage counting in one conditional UPDATE (and an insert for the first use of a period), so the cap holds across replicas.</summary>
public sealed class UsageCounter(SocialDbContext db) : IUsageCounter
{
    public async Task<bool> TryAddAsync(string network, string period, long units, long limit, CancellationToken ct)
    {
        if (units > limit) return false;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var rows = await db.Set<Core.Stats.ApiUsage>().Where(u => u.Network == network && u.Day == period && u.Units + units <= limit)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.Units, u => u.Units + units).SetProperty(u => u.Version, u => u.Version + 1), ct);
            if (rows == 1) return true;
            if (await db.Set<Core.Stats.ApiUsage>().AsNoTracking().AnyAsync(u => u.Network == network && u.Day == period, ct)) return false; // there, and over the limit
            var row = Core.Stats.ApiUsage.Start(network, period);
            row.Add(units);
            db.Add(row);
            try { await db.SaveChangesAsync(ct); db.Entry(row).State = EntityState.Detached; return true; }
            catch (DbUpdateException) { db.Entry(row).State = EntityState.Detached; } // another replica made the first row: count on it
        }
        return false;
    }

    public async Task RemoveAsync(string network, string period, long units, CancellationToken ct) =>
        await db.Set<Core.Stats.ApiUsage>().Where(u => u.Network == network && u.Day == period)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Units, u => u.Units >= units ? u.Units - units : 0).SetProperty(u => u.Version, u => u.Version + 1), ct);
}
