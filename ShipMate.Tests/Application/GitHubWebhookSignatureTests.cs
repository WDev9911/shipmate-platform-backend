using System.Security.Cryptography;
using System.Text;
using ShipMate.Application.Services;

namespace ShipMate.Tests.Application;

public class GitHubWebhookSignatureTests
{
    // The example from GitHub's documentation on validating webhook deliveries.
    private const string Secret = "It's a Secret to Everybody";
    private const string Signature = "sha256=757107ea0eb2509fc211221cce984b8a37570b6d7586c22c46f4379c8b043e17";
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("Hello, World!");

    [Fact]
    public void GitHubsOwnExample_IsValid() =>
        Assert.True(GitHubWebhookSignature.IsValid(Body, Signature, Secret));

    [Fact]
    public void ABodyChangedOnTheWay_IsRefused() =>
        Assert.False(GitHubWebhookSignature.IsValid(Encoding.UTF8.GetBytes("Hello, World?"), Signature, Secret));

    [Fact]
    public void ASignatureMadeWithAnotherSecret_IsRefused() =>
        Assert.False(GitHubWebhookSignature.IsValid(Body, Sign(Body, "a guess"), Secret));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void AMissingSignature_IsRefused(string? header) =>
        Assert.False(GitHubWebhookSignature.IsValid(Body, header, Secret));

    [Theory]
    [InlineData("757107ea0eb2509fc211221cce984b8a37570b6d7586c22c46f4379c8b043e17")]
    [InlineData("sha1=757107ea0eb2509fc211221cce984b8a37570b6d7586c22c46f4379c8b043e17")]
    [InlineData("sha256=757107ea0eb2509fc211221cce984b8a37570b6d7586c22c46f4379c8b043e1")]
    [InlineData("sha256=")]
    public void ASignatureNotInGitHubsForm_IsRefused(string header) =>
        Assert.False(GitHubWebhookSignature.IsValid(Body, header, Secret));

    // Anyone can compute an HMAC with an empty key: a server whose secret was never set must not accept it.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void WithoutAConfiguredSecret_EvenAMatchingSignature_IsRefused(string? secret) =>
        Assert.False(GitHubWebhookSignature.IsValid(Body, Sign(Body, secret ?? ""), secret));

    private static string Sign(byte[] body, string secret) =>
        "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body)).ToLowerInvariant();
}
