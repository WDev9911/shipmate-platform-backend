using ShipMate.Application.DTOs.Build;

namespace ShipMate.Application.Interfaces.Services;

public interface IGitHubPullRequestHandler
{
    /// <summary>
    /// Queues a check of the default branch when a pull request was merged into it. Any other pull request event is
    /// ignored.
    /// </summary>
    Task HandleAsync(GitHubPullRequestEvent pullRequest, string? deliveryId);
}
