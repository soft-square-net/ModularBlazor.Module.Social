using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using NSubstitute;
using soft.square.net.Organization.Contracts;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Social.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Social.UnitTests.Support;
using LegalEntityDto = soft.square.net.Organization.Contracts.LegalEntityDto;
using soft.square.net.WebApi.Modules.Social.UseCases;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Content;

/// <summary>Organization's real contract (Organization.Contracts) mapped onto what Social needs.</summary>
public class OrganizationLegalEntityTests
{
    private static LegalEntityDto Complete() => LegalEntityDto.Empty("seed", Guid.NewGuid()) with
    {
        LegalNameAr = "شركة", DisplayNameEn = "News", RegistrationNumber = "123", CountryCode = "EG", Address = "Cairo",
        Domains = [new("other.example", false), new("news.example", true)],
        ResponsiblePerson = new ResponsiblePersonDto(Guid.NewGuid(), "A. Head", null, false), ContactEmail = "press@news.example",
        Version = 3,
        Signer = new soft.square.net.Organization.Contracts.SignerDto(Guid.NewGuid(), "D. Head", "head", "Head of Development", "رئيس التطوير", Guid.NewGuid(), "Development", "التطوير", SignerUnitRules.Category)
    };

    [Fact]
    public void The_signer_is_mapped_and_the_platform_apps_need_it_but_a_plain_tenant_does_not()
    {
        var withSigner = OrganizationLegalEntityStatusReader.Map(Complete());
        Assert.Equal("D. Head", withSigner.Signer!.DisplayName);
        Assert.Equal("Head of Development", withSigner.Signer.PositionTitleEn);
        Assert.Equal("رئيس التطوير", withSigner.Signer.PositionTitleAr);
        Assert.Equal("Development", withSigner.Signer.UnitNameEn);
        Assert.Equal("category", withSigner.Signer.UnitRule);
        Assert.True(withSigner.IsComplete);
        Assert.True(withSigner.PlatformAppsComplete);

        var noSigner = OrganizationLegalEntityStatusReader.Map(Complete() with { Signer = null });
        Assert.True(noSigner.IsComplete);                       // a plain tenant is fine without one
        Assert.False(noSigner.PlatformAppsComplete);            // the platform apps are not
        Assert.Equal([LegalEntityFields.Signer], noSigner.MissingForPlatformApps);
        Assert.Null(noSigner.Signer);
    }

    [Fact]
    public void A_complete_record_opens_the_gate_and_carries_the_primary_domain_and_mailbox()
    {
        var status = OrganizationLegalEntityStatusReader.Map(Complete());

        Assert.True(status.IsComplete);
        Assert.Empty(status.MissingFields);
        Assert.Equal("news.example", status.PrimaryDomain);
        Assert.Equal("press@news.example", status.ContactMailbox);
        Assert.Equal("شركة", status.LegalNameAr);
    }

    [Fact]
    public void An_empty_record_and_no_record_list_what_is_missing_including_domains()
    {
        foreach (var entity in new[] { LegalEntityDto.Empty("seed", Guid.NewGuid()), null })
        {
            var status = OrganizationLegalEntityStatusReader.Map(entity);
            Assert.False(status.IsComplete);
            Assert.Contains(LegalEntityFields.Domains, status.MissingFields);
            Assert.Contains(LegalEntityFields.LegalName, status.MissingFields);
            Assert.Null(status.PrimaryDomain);
        }
    }

    [Fact]
    public void A_record_without_domains_is_incomplete_and_the_page_urls_are_not_required()
    {
        var status = OrganizationLegalEntityStatusReader.Map(Complete() with { Domains = [], PrivacyPolicyUrl = null, TermsUrl = null });

        Assert.Equal([LegalEntityFields.Domains], status.MissingFields);
        Assert.Equal(0, Complete().PrivacyPolicyUrl?.Length ?? 0); // the platform-level pages are hosted on the primary domain, not tenant fields
        Assert.True(OrganizationLegalEntityStatusReader.Map(Complete()).IsComplete);
    }

    private static (OrganizationLegalEntityStatusReader Reader, StubHandler Handler) Reader(StubHandler handler)
    {
        var tenant = Substitute.For<ITenantContext>();
        tenant.Tenant.Returns(new TenantInfo("acme", "acme", TenantStatus.Active, [], "", ""));
        var options = Options.Create(new SocialOptions { ApiBaseUrl = "https://gateway.test" });
        var gateway = new SocialGateway(new StubClients(handler), Substitute.For<IHttpContextAccessor>(), tenant, options);
        return (new OrganizationLegalEntityStatusReader(gateway, options, new CapturingLogger<OrganizationLegalEntityStatusReader>()), handler);
    }

    [Fact]
    public async Task It_reads_the_record_over_the_local_route_as_the_tenant()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(Complete(), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var (reader, handler) = Reader(StubHandler.Json(HttpStatusCode.OK, json));

        var status = await reader.GetStatusAsync(default);

        Assert.True(status.IsComplete);
        Assert.Equal("news.example", status.PrimaryDomain);
        var sent = Assert.Single(handler.Sent);
        Assert.Equal("/api/organization/" + LocalRoutes.LegalEntity, sent.Uri.AbsolutePath);
    }

    [Fact]
    public async Task Organization_not_installed_or_failing_keeps_the_gate_closed_and_says_so()
    {
        var (notInstalled, _) = Reader(StubHandler.Json(HttpStatusCode.NotFound, "{}"));
        var none = await notInstalled.GetStatusAsync(default);
        Assert.False(none.IsComplete);
        Assert.Contains(LegalEntityFields.Domains, none.MissingFields);

        var (broken, _) = Reader(StubHandler.Json(HttpStatusCode.InternalServerError, "oops"));
        var failed = await broken.GetStatusAsync(default);
        Assert.False(failed.IsComplete);
        Assert.False(failed.PlatformAppsComplete);
        Assert.Equal([OrganizationLegalEntityStatusReader.Unavailable], failed.MissingFields);

        var down = Reader(new StubHandler(_ => throw new HttpRequestException("down"))).Reader;
        Assert.Equal([OrganizationLegalEntityStatusReader.Unavailable], (await down.GetStatusAsync(default)).MissingFields);
    }
}
