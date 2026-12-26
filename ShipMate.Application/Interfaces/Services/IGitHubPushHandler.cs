using ShipMate.Application.DTOs.Build;

namespace ShipMate.Application.Interfaces.Services;

public interface IGitHubPushHandler
{
    /// <summary>
    /// Submits a push to a staging branch for the developer who holds its feature, as if they had pressed Submit, and
    /// queues a check of the default branch for a push to it. Any other push, and a submit ShipMate refuses, is logged
    /// and ignored.
    /// </summary>
    Task HandleAsync(GitHubPushEvent push, string? deliveryId);
}
