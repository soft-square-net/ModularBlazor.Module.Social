using System.Security.Cryptography;
using System.Text;

namespace soft.square.net.WebApi.Modules.Social.Core.Text;

/// <summary>The random values of an OAuth sign-in: the state and the PKCE verifier and challenge (RFC 7636, method S256).</summary>
public static class Pkce
{
    /// <summary>A random URL-safe string of <paramref name="bytes"/> random bytes.</summary>
    public static string RandomToken(int bytes = 32) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    /// <summary>The verifier: 43 to 128 URL-safe characters.</summary>
    public static string NewVerifier() => RandomToken(48);

    /// <summary>BASE64URL(SHA256(verifier)).</summary>
    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
