using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using ShipMate.API.Controllers;
using ShipMate.Application.Services;

namespace ShipMate.Tests.Api;

public class GitHubWebhookControllerTests
{
    private const string Secret = "the-webhook-secret";
    private const string DeliveryId = "72d3162e-cc78-11e3-81ab-4c9367dc0958";

    private const string PushPayload = """
        {
          "ref": "refs/heads/staging/dat-lich-1a2b3c4d-octocat",
          "before": "0d1a26e67d8f5eaf1f6ba5c57fc3c7d91ac0fd1c",
          "after": "6113728f27ae82c7b1a177c8d03f9e96e0adf246",
          "created": false,
          "deleted": false,
          "forced": false,
          "repository": {
            "id": 186853002,
            "name": "demo-app",
            "full_name": "acme/demo-app",
            "owner": { "name": "acme", "login": "acme", "id": 21031067 },
            "default_branch": "main"
          },
          "pusher": { "name": "octocat", "email": "octocat@example.com" },
          "sender": { "login": "octocat", "id": 583231 },
          "installation": { "id": 42, "node_id": "MDIzOkludGVncmF0aW9uSW5zdGFsbGF0aW9uNDI=" },
          "commits": [],
          "head_commit": null
        }
        """;

    private const string PullRequestPayload = """
        {
          "action": "closed",
          "number": 7,
          "pull_request": {
            "number": 7,
            "state": "closed",
            "merged": true,
            "merge_commit_sha": "6113728f27ae82c7b1a177c8d03f9e96e0adf246",
            "base": { "ref": "main", "sha": "0d1a26e67d8f5eaf1f6ba5c57fc3c7d91ac0fd1c" },
            "head": { "ref": "feature/dat-lich-1a2b3c4d-octocat", "sha": "5f2c1e0b7a9d3c4e8f1a2b3c4d5e6f7a8b9c0d1e" }
          },
          "repository": {
            "name": "demo-app",
            "owner": { "login": "acme", "id": 21031067 },
            "default_branch": "main"
          },
          "sender": { "login": "octocat", "id": 583231 },
          "installation": { "id": 42 }
        }
        """;

    private readonly GitHubWebhookQueue _queue = new();

    [Fact]
    public async Task ASignedPush_IsQueued_WithWhatTheHandlerNeeds()
    {
        var result = await ReceiveAsync(PushPayload, "push", Sign(PushPayload));

        Assert.Equal(StatusCodes.Status202Accepted, StatusOf(result));
        var job = Assert.IsType<QueuedPush>(Assert.Single(Queued()));
        Assert.Equal(DeliveryId, job.DeliveryId);
        Assert.Equal("refs/heads/staging/dat-lich-1a2b3c4d-octocat", job.Push.Ref);
        Assert.Equal("6113728f27ae82c7b1a177c8d03f9e96e0adf246", job.Push.After);
        Assert.False(job.Push.Deleted);
        Assert.Equal(583231, job.Push.Sender.Id);
        Assert.Equal("acme", job.Push.Repository.Owner.Login);
        Assert.Equal("demo-app", job.Push.Repository.Name);
        Assert.Equal("main", job.Push.Repository.DefaultBranch);
        Assert.Equal(42, job.Push.Installation!.Id);
    }

    [Fact]
    public async Task ASignedPullRequestEvent_IsQueued()
    {
        var result = await ReceiveAsync(PullRequestPayload, "pull_request", Sign(PullRequestPayload));

        Assert.Equal(StatusCodes.Status202Accepted, StatusOf(result));
        var job = Assert.IsType<QueuedPullRequest>(Assert.Single(Queued()));
        Assert.Equal(DeliveryId, job.DeliveryId);
        Assert.Equal("closed", job.PullRequest.Action);
        Assert.True(job.PullRequest.PullRequest.Merged);
        Assert.Equal("main", job.PullRequest.PullRequest.Base.Ref);
        Assert.Equal("main", job.PullRequest.Repository.DefaultBranch);
        Assert.Equal(42, job.PullRequest.Installation!.Id);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{"action":"closed","repository":{"name":"demo-app"}}""")]
    public async Task APullRequestEventThatCantBeRead_IsABadRequest(string payload)
    {
        var result = await ReceiveAsync(payload, "pull_request", Sign(payload));

        Assert.Equal(StatusCodes.Status400BadRequest, StatusOf(result));
        Assert.Empty(Queued());
    }

    [Fact]
    public async Task AWrongSignature_IsRefused_AndNothingIsQueued()
    {
        var result = await ReceiveAsync(PushPayload, "push", Sign("{}"));

        Assert.Equal(StatusCodes.Status401Unauthorized, StatusOf(result));
        Assert.Empty(Queued());
    }

    [Fact]
    public async Task AMissingSignature_IsRefused() =>
        Assert.Equal(StatusCodes.Status401Unauthorized, StatusOf(await ReceiveAsync(PushPayload, "push", signature: null)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task WithoutAConfiguredSecret_EverythingIsRefused(string? secret)
    {
        var result = await ReceiveAsync(PushPayload, "push", SignWith(PushPayload, ""), secret);

        Assert.Equal(StatusCodes.Status401Unauthorized, StatusOf(result));
        Assert.Empty(Queued());
    }

    // The signature comes first: an unsigned request learns nothing, not even which events are handled.
    [Fact]
    public async Task AnUnsignedPing_IsRefusedToo() =>
        Assert.Equal(StatusCodes.Status401Unauthorized, StatusOf(await ReceiveAsync("""{"zen":"Keep it simple."}""", "ping", signature: null)));

    [Fact]
    public async Task ThePingGitHubSendsWhenTheWebhookIsSetUp_IsAnswered()
    {
        const string ping = """{"zen":"Keep it simple.","hook_id":1}""";

        var result = await ReceiveAsync(ping, "ping", Sign(ping));

        Assert.Equal(StatusCodes.Status200OK, StatusOf(result));
        Assert.Empty(Queued());
    }

    [Theory]
    [InlineData("installation")]
    [InlineData("issues")]
    [InlineData(null)]
    public async Task OtherEvents_AreAnswered_ButNotQueued(string? gitHubEvent)
    {
        var result = await ReceiveAsync(PushPayload, gitHubEvent, Sign(PushPayload));

        Assert.Equal(StatusCodes.Status200OK, StatusOf(result));
        Assert.Empty(Queued());
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    // Signed and valid JSON, but not a push: no branch, no commit.
    [InlineData("""{"zen":"Keep it simple."}""")]
    [InlineData("""{"ref":"refs/heads/staging/x","sender":{"id":1},"repository":{"name":"demo-app"}}""")]
    public async Task APushThatCantBeRead_IsABadRequest(string payload)
    {
        var result = await ReceiveAsync(payload, "push", Sign(payload));

        Assert.Equal(StatusCodes.Status400BadRequest, StatusOf(result));
        Assert.Empty(Queued());
    }

    [Fact]
    public async Task ABodyOverTheSizeLimit_IsAnsweredWithTheServersStatus()
    {
        var controller = Controller(Secret);
        controller.HttpContext.Request.Body = new OverTheLimitStream();

        var result = await controller.Receive(CancellationToken.None);

        Assert.Equal(StatusCodes.Status413PayloadTooLarge, StatusOf(result));
        Assert.Empty(Queued());
    }

    private async Task<IActionResult> ReceiveAsync(string payload, string? gitHubEvent, string? signature, string? secret = Secret)
    {
        var controller = Controller(secret);
        var request = controller.HttpContext.Request;
        request.Body = new MemoryStream(Encoding.UTF8.GetBytes(payload));
        request.Headers[GitHubWebhookController.DeliveryHeader] = DeliveryId;
        if (gitHubEvent is not null)
        {
            request.Headers[GitHubWebhookController.EventHeader] = gitHubEvent;
        }

        if (signature is not null)
        {
            request.Headers[GitHubWebhookSignature.HeaderName] = signature;
        }

        return await controller.Receive(CancellationToken.None);
    }

    private GitHubWebhookController Controller(string? secret)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [GitHubWebhookController.SecretKey] = secret })
            .Build();

        return new GitHubWebhookController(_queue, configuration, NullLogger<GitHubWebhookController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    private List<QueuedGitHubWork> Queued()
    {
        var jobs = new List<QueuedGitHubWork>();
        while (_queue.Reader.TryRead(out var job))
        {
            jobs.Add(job);
        }

        return jobs;
    }

    private static int? StatusOf(IActionResult result) => (result as IStatusCodeActionResult)?.StatusCode;

    private static string Sign(string payload) => SignWith(payload, Secret);

    private static string SignWith(string payload, string secret) =>
        "sha256=" + Convert.ToHexString(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();

    // What Kestrel's request body does once more than [RequestSizeLimit] bytes have come in.
    private sealed class OverTheLimitStream : MemoryStream
    {
        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken) =>
            throw TooLarge();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw TooLarge();

        private static BadHttpRequestException TooLarge() =>
            new("Request body too large.", StatusCodes.Status413PayloadTooLarge);
    }
}
