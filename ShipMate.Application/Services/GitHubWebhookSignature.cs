using System.Security.Cryptography;
using System.Text;

namespace ShipMate.Application.Services;

/// <summary>
/// Checks the X-Hub-Signature-256 header GitHub puts on every webhook: an HMAC SHA-256 of the raw body, keyed with the
/// secret set on the GitHub App. The endpoint is open to the internet, so this is the only proof a request came from GitHub.
/// </summary>
public static class GitHubWebhookSignature
{
    public const string HeaderName = "X-Hub-Signature-256";

    private const string Prefix = "sha256=";

    public static bool IsValid(byte[] body, string? header, string? secret)
    {
        // No secret configured means nobody can be trusted: refuse everything rather than accept anyone.
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrEmpty(header))
        {
            return false;
        }

        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body);
        var expected = Prefix + Convert.ToHexString(hash).ToLowerInvariant();

        // A comparison that stops at the first wrong character tells an attacker, by its timing, how much they got right.
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(header));
    }
}
