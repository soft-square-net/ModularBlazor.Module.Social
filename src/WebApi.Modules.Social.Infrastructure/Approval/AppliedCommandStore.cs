using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Contracts.Workflows;
using soft.square.net.WebApi.Modules.Social.Core.Approval;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Data;
using soft.square.net.WebApi.Modules.Social.UseCases.Approval;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Approval;

/// <summary>
/// Remembers the workflow commands carried out. <see cref="SaveAsync"/> saves the changed post (already tracked by the same
/// context) and the command in one SaveChanges: one transaction, a unique command id, and the post's concurrency token, so a
/// command sent twice at once changes the post once.
/// </summary>
public sealed class AppliedCommandStore(SocialDbContext db) : IAppliedCommandStore
{
    public async Task<AppliedCommand?> FindAsync(string commandId, CancellationToken ct) =>
        await db.AppliedCommands.AsNoTracking().FirstOrDefaultAsync(c => c.CommandId == commandId, ct);

    public async Task SaveAsync(SocialPost post, AppliedCommand command, CancellationToken ct)
    {
        db.AppliedCommands.Add(command);
        await db.SaveChangesAsync(ct);
    }
}
