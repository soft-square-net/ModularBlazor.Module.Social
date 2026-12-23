using soft.square.net.WebApi.Modules.Social.Core;
using soft.square.net.WebApi.Modules.Social.Core.Rules;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.Core.Approval;
using soft.square.net.WebApi.Modules.Social.Core.Audit;
using soft.square.net.WebApi.Modules.Social.Core.Posts;
using soft.square.net.WebApi.Modules.Social.Core.Stats;

namespace soft.square.net.WebApi.Modules.Social.Infrastructure.Data.Config;

public sealed class AccountConfiguration : IEntityTypeConfiguration<SocialAccount>
{
    public void Configure(EntityTypeBuilder<SocialAccount> account)
    {
        account.ToTable("accounts");
        account.Property(a => a.Network).HasMaxLength(SocialAccount.NetworkLength);
        account.Property(a => a.ExternalId).HasMaxLength(SocialAccount.ExternalIdLength);
        account.Property(a => a.DisplayName).HasMaxLength(SocialAccount.DisplayNameLength);
        account.Property(a => a.Status).HasConversion<int>();
        account.Property(a => a.SecretRef).HasMaxLength(SocialAccount.SecretRefLength);
        account.Property(a => a.PosterIds).HasMaxLength(SocialAccount.PostersLength);
        account.Property(a => a.ConnectedBy).HasMaxLength(SocialAccount.UserIdLength);
        account.Property(a => a.LastError).HasMaxLength(SocialAccount.ErrorLength);
        account.Property(a => a.PlatformUserId).HasMaxLength(SocialAccount.PlatformUserIdLength);
        account.HasIndex(a => new { a.TenantId, a.Network, a.PlatformUserId }); // a network's deletion callback finds the person's accounts
        account.Property(a => a.Version).IsConcurrencyToken();
        account.Property<string?>("LeaseOwner").HasMaxLength(40);
        account.Property<long>("LeaseUntilTicks").HasDefaultValue(0L); // see AccountLeases
        account.Ignore(a => a.Posters);
        account.Ignore(a => a.HasSecret);
        account.Ignore(a => a.CanPublish);
        // One row per account of a network, whatever its status (connecting it again reuses the row).
        account.HasIndex(a => new { a.TenantId, a.Network, a.ExternalId }).IsUnique();
    }
}

public sealed class PostConfiguration : IEntityTypeConfiguration<SocialPost>
{
    public void Configure(EntityTypeBuilder<SocialPost> post)
    {
        post.ToTable("posts");
        post.Property(p => p.StoryId).HasMaxLength(SocialPost.StoryIdLength);
        post.Property(p => p.Revision).HasMaxLength(SocialPost.RevisionLength);
        post.Property(p => p.Culture).HasMaxLength(SocialPost.CultureLength);
        post.Property(p => p.Network).HasMaxLength(SocialAccount.NetworkLength);
        post.Property(p => p.State).HasConversion<int>();
        post.Property(p => p.Text).HasMaxLength(SocialPost.TextLength);
        post.Property(p => p.LinkUrl).HasMaxLength(SocialPost.UrlLength);
        post.Property(p => p.ImageUrl).HasMaxLength(SocialPost.UrlLength);
        post.Property(p => p.IdempotencyKey).HasMaxLength(SocialPost.KeyLength);
        post.Property(p => p.ExternalId).HasMaxLength(SocialPost.ExternalIdLength);
        post.Property(p => p.ExternalUrl).HasMaxLength(SocialPost.UrlLength);
        post.Property(p => p.Error).HasMaxLength(SocialPost.ErrorLength);
        post.Property(p => p.CreatedBy).HasMaxLength(SocialAccount.UserIdLength);
        post.Property(p => p.ActedBy).HasMaxLength(SocialAccount.UserIdLength);
        post.Property(p => p.Version).IsConcurrencyToken();
        post.Property(p => p.Source).HasMaxLength(20);
        post.Property(p => p.ApprovalOccurrence).HasMaxLength(AppliedCommand.IdLength);
        post.Property(p => p.ApprovalRunId).HasMaxLength(AppliedCommand.IdLength);
        post.Property(p => p.SubmittedBy).HasMaxLength(SocialAccount.UserIdLength);
        post.Property(p => p.ApprovedBy).HasMaxLength(SocialAccount.UserIdLength);
        post.Property(p => p.RejectedBy).HasMaxLength(SocialAccount.UserIdLength);
        post.Property(p => p.RejectionReason).HasMaxLength(SocialPost.ReasonLength);
        post.Property(p => p.LeaseOwner).HasMaxLength(200);
        // The scheduler's query: scheduled posts by due time.
        post.HasIndex(p => new { p.TenantId, p.State, p.DueAt });
        // The idempotency record: a story version goes to an account once.
        post.HasIndex(p => new { p.TenantId, p.IdempotencyKey }).IsUnique();
        post.HasIndex(p => new { p.TenantId, p.CreatedAt });
        post.HasIndex(p => new { p.TenantId, p.StoryId });
    }
}

public sealed class PostVideoConfiguration : IEntityTypeConfiguration<PostVideo>
{
    public void Configure(EntityTypeBuilder<PostVideo> video)
    {
        // One row per YouTube post; the key is the post's id (no foreign key: the row is inert without its post).
        video.ToTable("post_videos");
        video.Property(v => v.Id).ValueGeneratedNever();
        video.Property(v => v.SourceRef).HasMaxLength(PostVideo.SourceLength);
        video.Property(v => v.Title).HasMaxLength(PostVideo.TitleLength);
        video.Property(v => v.TagList).HasMaxLength(PostVideo.TagsChars * 2);
        video.Property(v => v.Privacy).HasConversion<int>();
        video.Property(v => v.ActualPrivacy).HasConversion<int?>();
        video.Property(v => v.CategoryId).HasMaxLength(PostVideo.CategoryLength);
        video.Property(v => v.Language).HasMaxLength(PostVideo.LanguageLength);
        video.Property(v => v.UploadSessionRef).HasMaxLength(PostVideo.SessionRefLength);
        video.Property(v => v.VideoId).HasMaxLength(PostVideo.VideoIdLength);
        video.Property(v => v.Version).IsConcurrencyToken();
        video.Ignore(v => v.Tags);
        video.Ignore(v => v.PrivateUntilAudit);
        video.Ignore(v => v.Signature);
        video.HasIndex(v => new { v.TenantId, v.VideoId });
    }
}

public sealed class SocialMetricConfiguration : IEntityTypeConfiguration<SocialMetric>
{
    public void Configure(EntityTypeBuilder<SocialMetric> m)
    {
        m.ToTable("post_metrics");
        m.Property(x => x.Id).ValueGeneratedNever();
        m.Property(x => x.Network).HasMaxLength(32);
        m.Property(x => x.LeaseOwner).HasMaxLength(200);
        m.Property(x => x.LastError).HasMaxLength(SocialMetric.ErrorLength);
        m.Property(x => x.Version).IsConcurrencyToken();
        m.HasIndex(x => new { x.TenantId, x.PostId }).IsUnique();
        m.HasIndex(x => new { x.TenantId, x.NextFetchAt });
    }
}

public sealed class SocialCommentConfiguration : IEntityTypeConfiguration<SocialComment>
{
    public void Configure(EntityTypeBuilder<SocialComment> c)
    {
        c.ToTable("post_comments");
        c.Property(x => x.Id).ValueGeneratedNever();
        c.Property(x => x.Network).HasMaxLength(32);
        c.Property(x => x.ExternalId).HasMaxLength(SocialComment.ExternalIdLength);
        c.Property(x => x.ParentExternalId).HasMaxLength(SocialComment.ExternalIdLength);
        c.Property(x => x.AuthorName).HasMaxLength(SocialComment.AuthorLength);
        c.Property(x => x.Text).HasMaxLength(SocialComment.TextLength);
        c.HasIndex(x => new { x.TenantId, x.PostId, x.ExternalId }).IsUnique();
        c.HasIndex(x => new { x.TenantId, x.PostedAt });
    }
}

public sealed class ApiUsageConfiguration : IEntityTypeConfiguration<ApiUsage>
{
    public void Configure(EntityTypeBuilder<ApiUsage> u)
    {
        u.ToTable("api_usage");
        u.Property(x => x.Id).ValueGeneratedNever();
        u.Property(x => x.Network).HasMaxLength(32);
        u.Property(x => x.Day).HasMaxLength(10);
        u.Property(x => x.Version).IsConcurrencyToken();
        u.HasIndex(x => new { x.TenantId, x.Network, x.Day }).IsUnique();
    }
}

public sealed class AuditConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> audit)
    {
        audit.ToTable("audit");
        audit.Property(e => e.UserId).HasMaxLength(SocialAccount.UserIdLength);
        audit.Property(e => e.ActorId).HasMaxLength(SocialAccount.UserIdLength);
        audit.Property(e => e.Action).HasMaxLength(AuditEntry.ActionLength);
        audit.Property(e => e.Detail).HasMaxLength(AuditEntry.DetailLength);
        audit.HasIndex(e => new { e.TenantId, e.At });
    }
}

public sealed class OAuthStateConfiguration : IEntityTypeConfiguration<OAuthState>
{
    public void Configure(EntityTypeBuilder<OAuthState> state)
    {
        state.ToTable("oauth_states");
        state.Property(s => s.State).HasMaxLength(OAuthState.StateLength);
        state.Property(s => s.Network).HasMaxLength(SocialAccount.NetworkLength);
        state.Property(s => s.UserId).HasMaxLength(SocialAccount.UserIdLength);
        state.Property(s => s.VerifierRef).HasMaxLength(SocialAccount.SecretRefLength);
        state.Property(s => s.UserTokenRef).HasMaxLength(SocialAccount.SecretRefLength);
        state.HasIndex(s => s.State).IsUnique();
    }
}

public sealed class TenantAppConfiguration : IEntityTypeConfiguration<TenantApp>
{
    public void Configure(EntityTypeBuilder<TenantApp> app)
    {
        app.ToTable("tenant_apps");
        app.Property(a => a.Id).ValueGeneratedNever();
        app.Property(a => a.Network).HasMaxLength(SocialAccount.NetworkLength);
        app.Property(a => a.ClientId).HasMaxLength(TenantApp.ClientIdLength);
        app.Property(a => a.SecretRef).HasMaxLength(TenantApp.SecretRefLength);
        app.Property(a => a.SetBy).HasMaxLength(SocialAccount.UserIdLength);
        app.Property(a => a.Version).IsConcurrencyToken();
        app.HasIndex(a => new { a.TenantId, a.Network }).IsUnique();
    }
}

public sealed class PlatformSettingsConfiguration : IEntityTypeConfiguration<PlatformSettings>
{
    public void Configure(EntityTypeBuilder<PlatformSettings> settings)
    {
        settings.ToTable("platform_settings");
        settings.Property(s => s.ContactMailbox).HasMaxLength(PlatformSettings.MailboxLength);
        settings.Property(s => s.UpdatedBy).HasMaxLength(SocialAccount.UserIdLength);
        // One row per tenant: a second concurrent first save loses on this index.
        settings.HasIndex(s => s.TenantId).IsUnique();
    }
}

public sealed class RuleConfiguration : IEntityTypeConfiguration<SocialRule>
{
    public void Configure(EntityTypeBuilder<SocialRule> rule)
    {
        rule.ToTable("rules");
        rule.Property(r => r.Name).HasMaxLength(SocialRule.NameLength);
        rule.Property(r => r.Cultures).HasMaxLength(SocialRule.ListLength);
        rule.Property(r => r.SectionPaths).HasMaxLength(SocialRule.ListLength);
        rule.Property(r => r.CategoryIds).HasMaxLength(SocialRule.ListLength);
        rule.Property(r => r.TextTemplate).HasMaxLength(SocialRule.TemplateLength);
        rule.Property(r => r.Source).HasMaxLength(RuleSources.Length).HasDefaultValue(RuleSources.Story);
        rule.Property(r => r.CreatedBy).HasMaxLength(SocialAccount.UserIdLength);
        rule.Property(r => r.Version).IsConcurrencyToken();
        rule.HasIndex(r => new { r.TenantId, r.Name });
    }
}

public sealed class AppliedCommandConfiguration : IEntityTypeConfiguration<AppliedCommand>
{
    public void Configure(EntityTypeBuilder<AppliedCommand> command)
    {
        command.ToTable("applied_commands");
        command.Property(c => c.CommandId).HasMaxLength(AppliedCommand.IdLength);
        command.Property(c => c.RequestHash).HasMaxLength(AppliedCommand.HashLength);
        command.Property(c => c.ResponseJson).HasMaxLength(AppliedCommand.ResponseLength);
        // One command id is carried out once per tenant: a second concurrent save of the same id fails here.
        command.HasIndex(c => new { c.TenantId, c.CommandId }).IsUnique();
    }
}

public sealed class DataDeletionRequestConfiguration : IEntityTypeConfiguration<DataDeletionRequest>
{
    public void Configure(EntityTypeBuilder<DataDeletionRequest> request)
    {
        request.ToTable("deletion_requests");
        request.Property(r => r.Id).ValueGeneratedNever();
        request.Property(r => r.Code).HasMaxLength(DataDeletionRequest.CodeLength);
        request.Property(r => r.Network).HasMaxLength(DataDeletionRequest.NetworkLength);
        request.Property(r => r.UserHash).HasMaxLength(64);
        request.Property(r => r.PlatformUserId).HasMaxLength(SocialAccount.PlatformUserIdLength);
        request.Property(r => r.Status).HasConversion<int>();
        request.Property(r => r.LastError).HasMaxLength(DataDeletionRequest.ErrorLength);
        request.Property(r => r.Version).IsConcurrencyToken();
        request.Ignore(r => r.Due);
        request.HasIndex(r => new { r.TenantId, r.Code }).IsUnique();
        request.HasIndex(r => new { r.TenantId, r.Network, r.UserHash });
    }
}

public sealed class LegalSnapshotConfiguration : IEntityTypeConfiguration<soft.square.net.WebApi.Modules.Social.Core.Legal.LegalSnapshot>
{
    public void Configure(EntityTypeBuilder<soft.square.net.WebApi.Modules.Social.Core.Legal.LegalSnapshot> snapshot)
    {
        snapshot.ToTable("legal_snapshots");
        snapshot.Property(s => s.Id).ValueGeneratedNever();
        snapshot.Property(s => s.LegalNameAr).HasMaxLength(soft.square.net.WebApi.Modules.Social.Core.Legal.LegalSnapshot.NameLength);
        snapshot.Property(s => s.LegalNameEn).HasMaxLength(soft.square.net.WebApi.Modules.Social.Core.Legal.LegalSnapshot.NameLength);
        snapshot.Property(s => s.PrimaryDomain).HasMaxLength(soft.square.net.WebApi.Modules.Social.Core.Legal.LegalSnapshot.DomainLength);
        snapshot.Property(s => s.Missing).HasMaxLength(soft.square.net.WebApi.Modules.Social.Core.Legal.LegalSnapshot.MissingLength);
        snapshot.Ignore(s => s.MissingFields);
        snapshot.HasIndex(s => s.TenantId).IsUnique(); // one row per tenant
    }
}

public sealed class PendingRevocationConfiguration : IEntityTypeConfiguration<PendingRevocation>
{
    public void Configure(EntityTypeBuilder<PendingRevocation> revocation)
    {
        revocation.ToTable("pending_revocations");
        revocation.Property(r => r.Id).ValueGeneratedNever();
        revocation.Property(r => r.Network).HasMaxLength(PendingRevocation.NetworkLength);
        revocation.Property(r => r.SecretRef).HasMaxLength(500);
        revocation.Property(r => r.LastError).HasMaxLength(PendingRevocation.ErrorLength);
        revocation.Property(r => r.Version).IsConcurrencyToken();
        revocation.HasIndex(r => new { r.TenantId, r.NextAttemptAt });
    }
}
