using ShipMate.Application.DTOs.Build;

namespace ShipMate.Application.Interfaces.Services;

public interface IGitHubWebhookQueue
{
    /// <summary>
    /// Hands a push GitHub reported to the background, so the webhook can answer GitHub at once.
    /// </summary>
    /// <param name="deliveryId">GitHub's X-GitHub-Delivery, to find the delivery in the App's Recent Deliveries.</param>
    void Enqueue(GitHubPushEvent push, string? deliveryId);

    /// <summary>Hands a pull request event GitHub reported to the background, like a push.</summary>
    void Enqueue(GitHubPullRequestEvent pullRequest, string? deliveryId);

    /// <summary>
    /// Asks for a workspace's default branch to be checked. The same worker runs every such check, one at a time, so two
    /// of them can't record the same commit twice.
    /// </summary>
    void Enqueue(MainCheck check);
}
