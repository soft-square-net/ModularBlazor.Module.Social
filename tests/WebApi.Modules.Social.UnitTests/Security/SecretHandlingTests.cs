using System.Reflection;
using System.Text.Json;
using soft.square.net.WebApi.Modules.Social.Core.Accounts;
using soft.square.net.WebApi.Modules.Social.UseCases;
using soft.square.net.WebApi.Modules.Social.UseCases.Ports;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Security;

/// <summary>A token never leaves the module: not in an answer, not in a message. These tests keep that true.</summary>
public class SecretHandlingTests
{
    [Fact]
    public void An_account_answer_has_no_token_and_no_vault_reference()
    {
        var account = SocialAccount.Connect(Guid.NewGuid(), "telegram", "-1001", "Newsroom", "vault://secret/ref-123", "user-1", DateTimeOffset.UtcNow);

        var json = JsonSerializer.Serialize(AccountDto.From(account));

        Assert.DoesNotContain("vault://", json);
        Assert.DoesNotContain("ref-123", json);
        Assert.Contains("\"hasToken\":true", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void No_dto_has_a_property_that_could_hold_a_secret()
    {
        var banned = new[] { "token", "secret", "credential", "password", "reference", "secretref", "verifier" };
        var dtos = typeof(AccountDto).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(AccountDto).Namespace && t.Name.EndsWith("Dto", StringComparison.Ordinal));

        foreach (var type in dtos)
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                Assert.DoesNotContain(property.Name.ToLowerInvariant(), banned);
    }

    [Fact]
    public void The_page_dto_for_facebook_names_pages_without_their_tokens()
    {
        var names = typeof(FacebookPageDto).GetProperties().Select(p => p.Name).ToList();
        Assert.DoesNotContain(names, n => n.Contains("Token", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Redact_masks_each_secret_everywhere_it_appears()
    {
        var text = Redact.Secrets("a TOKEN b TOKEN c SECRET", "TOKEN", "SECRET", null, "");
        Assert.Equal("a *** b *** c ***", text);
        Assert.Equal("", Redact.Secrets(null, "x"));
    }

    [Fact]
    public void The_stored_account_forgets_its_secret_reference_on_disconnect()
    {
        var account = SocialAccount.Connect(Guid.NewGuid(), "telegram", "-1001", "Newsroom", "ref-1", "user-1", DateTimeOffset.UtcNow);

        var old = account.Disconnect(DateTimeOffset.UtcNow);

        Assert.Equal("ref-1", old);
        Assert.False(account.HasSecret);
        Assert.Equal(AccountStatus.Disconnected, account.Status);
    }
}
