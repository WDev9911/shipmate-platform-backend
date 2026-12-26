using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShipMate.Application.DTOs.Build;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;

namespace ShipMate.API.Controllers;

/// <summary>
/// Where GitHub delivers the App's webhooks. It checks the signature and queues the event, nothing more: GitHub gives up
/// on a delivery after 10 seconds, and what follows from an event calls GitHub and the database several times.
/// </summary>
[ApiController]
[Route("api/webhooks/github")]
[AllowAnonymous] // GitHub has no ShipMate token: the signature is what proves the request came from it.
public class GitHubWebhookController : ControllerBase
{
    public const string EventHeader = "X-GitHub-Event";
    public const string DeliveryHeader = "X-GitHub-Delivery";
    public const string SecretKey = "GitHubApp:WebhookSecret";

    // A push lists its commits, so the payload grows with them; a few megabytes is far above any real push.
    private const long MaxBodyBytes = 5_000_000;

    private readonly IGitHubWebhookQueue _queue;
    private readonly IConfiguration _configuration;
    private readonly ILogger<GitHubWebhookController> _logger;

    public GitHubWebhookController(
        IGitHubWebhookQueue queue, IConfiguration configuration, ILogger<GitHubWebhookController> logger)
    {
        _queue = queue;
        _configuration = configuration;
        _logger = logger;
    }

    [HttpPost]
    [RequestSizeLimit(MaxBodyBytes)]
    public async Task<IActionResult> Receive(CancellationToken cancellationToken)
    {
        // The signature is over the exact bytes GitHub sent, so the body is read raw rather than bound to a model.
        byte[] body;
        try
        {
            using var buffer = new MemoryStream();
            await Request.Body.CopyToAsync(buffer, cancellationToken);
            body = buffer.ToArray();
        }
        catch (BadHttpRequestException ex)
        {
            // Over the size limit (413) or cut off on the way (400).
            return StatusCode(ex.StatusCode);
        }

        var deliveryId = Header(DeliveryHeader);
        var secret = _configuration[SecretKey];
        if (!GitHubWebhookSignature.IsValid(body, Header(GitHubWebhookSignature.HeaderName), secret))
        {
            if (string.IsNullOrWhiteSpace(secret))
            {
                _logger.LogWarning("Refused GitHub delivery {DeliveryId}: {SecretKey} is not set.", deliveryId, SecretKey);
            }
            else
            {
                _logger.LogWarning("Refused GitHub delivery {DeliveryId}: the signature doesn't match.", deliveryId);
            }

            return Unauthorized();
        }

        var gitHubEvent = Header(EventHeader);
        switch (gitHubEvent)
        {
            case "push":
                var push = Read<GitHubPushEvent>(body);
                if (push is null)
                {
                    break;
                }

                _queue.Enqueue(push, deliveryId);
                _logger.LogInformation("Queued GitHub delivery {DeliveryId}: push to {Ref} of {Owner}/{Repository}.",
                    deliveryId, push.Ref, push.Repository.Owner.Login, push.Repository.Name);
                return StatusCode(StatusCodes.Status202Accepted);

            case "pull_request":
                var pullRequest = Read<GitHubPullRequestEvent>(body);
                if (pullRequest is null)
                {
                    break;
                }

                _queue.Enqueue(pullRequest, deliveryId);
                _logger.LogInformation("Queued GitHub delivery {DeliveryId}: pull request #{Number} {Action} of {Owner}/{Repository}.",
                    deliveryId, pullRequest.PullRequest.Number, pullRequest.Action, pullRequest.Repository.Owner.Login,
                    pullRequest.Repository.Name);
                return StatusCode(StatusCodes.Status202Accepted);

            default:
                // "ping" when the webhook is set up, and any other event the App may be subscribed to: received, nothing to do.
                return Ok();
        }

        _logger.LogWarning("Couldn't read GitHub delivery {DeliveryId} as a {Event} event.", deliveryId, gitHubEvent);
        return BadRequest();
    }

    private static T? Read<T>(byte[] body) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(body);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private string? Header(string name)
    {
        var value = Request.Headers[name].ToString();
        return value.Length == 0 ? null : value;
    }
}
