using ShipMate.Application.DTOs.Build;

namespace ShipMate.Application.Interfaces.Services;

public interface IGitHubWebhookQueue
{
    /// <summary>
    /// Hands a push GitHub reported to the background, so the webhook can answer GitHub at once.
    /// </summary>
    /// <param name="deliveryId">GitHub's X-GitHub-Delivery, to find the delivery in the App's Recent Deliveries.</param>
    void Enqueue(GitHubPushEvent push, string? deliveryId);
}
