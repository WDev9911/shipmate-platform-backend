using ShipMate.Application.DTOs.Build;

namespace ShipMate.Application.Interfaces.Services;

public interface IGitHubPushHandler
{
    /// <summary>
    /// Submits a push to a staging branch for the developer who holds its feature, as if they had pressed Submit.
    /// Any other push, and a submit ShipMate refuses, is logged and ignored.
    /// </summary>
    Task HandleAsync(GitHubPushEvent push, string? deliveryId);
}
