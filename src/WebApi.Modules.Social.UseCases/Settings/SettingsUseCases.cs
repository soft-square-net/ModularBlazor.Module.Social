using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UseCases.Settings;

/// <summary>What the platform apps need before they can be used: the contact mailbox the reviewers write to is set.</summary>
public sealed class PlatformApps(IReadRepository<PlatformSettings> settings)
{
    public Task<PlatformSettings?> GetAsync(CancellationToken ct) => settings.FirstOrDefaultAsync(new PlatformSettingsSpec(), ct);

    public async Task<bool> MailboxSetAsync(CancellationToken ct) => MailboxRules.IsValid((await GetAsync(ct))?.ContactMailbox);

    /// <summary>The OAuth apps (Facebook now; Google later) are off until the contact mailbox is set.</summary>
    public async Task<Result> CheckReadyAsync(CancellationToken ct) =>
        await MailboxSetAsync(ct)
            ? Result.Success()
            : Result.Conflict("The platform apps need a contact mailbox first (Settings > Platform apps): it is the address the Meta and Google reviewers write to.");
}

public sealed record GetSettingsQuery : IQuery<Result<SettingsDto>>;

public sealed class GetSettingsHandler(PlatformApps apps, ILegalEntityStatusReader legal, Legal.LegalSnapshots? legalCopy = null,
    Microsoft.Extensions.Options.IOptions<SocialOptions>? options = null) : IQueryHandler<GetSettingsQuery, Result<SettingsDto>>
{
    public async ValueTask<Result<SettingsDto>> Handle(GetSettingsQuery query, CancellationToken ct)
    {
        var stored = await apps.GetAsync(ct);
        var status = await legal.GetStatusAsync(ct);
        if (legalCopy is not null) await legalCopy.RefreshAsync(status, ct);
        var ready = MailboxRules.IsValid(stored?.ContactMailbox);
        // The pages answer only when the organisation's details and the mailbox are there, so the addresses are shown only then.
        var urls = ready && status.IsComplete ? Legal.LegalUrls.Build(options?.Value.Legal.BaseUrl, status.PrimaryDomain) : null;
        return new SettingsDto(stored?.ContactMailbox, stored?.UpdatedAt, stored?.UpdatedBy, ready, status.PrimaryDomain, LegalEntityDto.From(status), urls);
    }
}

/// <summary>Sets the platform apps' contact mailbox (validated; every change is audited).</summary>
public sealed record UpdateSettingsCommand(string ContactMailbox) : ICommand<Result<SettingsDto>>;

public sealed class UpdateSettingsHandler(IRepository<PlatformSettings> settings, PlatformApps apps, ILegalEntityStatusReader legal, AuditTrail audit,
    IAccessScopes access, TimeProvider clock, Legal.LegalSnapshots? legalCopy = null,
    Microsoft.Extensions.Options.IOptions<SocialOptions>? options = null) : ICommandHandler<UpdateSettingsCommand, Result<SettingsDto>>
{
    public async ValueTask<Result<SettingsDto>> Handle(UpdateSettingsCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<SettingsDto>.Unauthorized("Sign in first.");
        var mailbox = command.ContactMailbox?.Trim() ?? "";
        if (!MailboxRules.IsValid(mailbox)) return Result<SettingsDto>.Invalid(new ValidationError("The contact mailbox must be one email address, like press@example.com."));

        var now = clock.GetUtcNow();
        var stored = await settings.FirstOrDefaultAsync(new PlatformSettingsSpec(), ct);
        string? before = stored?.ContactMailbox;
        var read = new GetSettingsHandler(apps, legal, legalCopy, options);
        if (stored is null) await settings.AddAsync(stored = PlatformSettings.Create(mailbox, me, now), ct);
        else if (!string.Equals(stored.ContactMailbox, mailbox, StringComparison.Ordinal))
        {
            stored.SetContactMailbox(mailbox, me, now);
            await settings.UpdateAsync(stored, ct);
        }
        else return await read.Handle(new GetSettingsQuery(), ct); // unchanged: nothing to audit

        await audit.RecordAsync(AuditActions.SettingsChanged, null, null, $"contact mailbox: {before ?? "(none)"} -> {mailbox}", ct);
        return await read.Handle(new GetSettingsQuery(), ct);
    }
}
