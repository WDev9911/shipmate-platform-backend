using ShipMate.Application.DTOs.Build;

namespace ShipMate.Application.Interfaces.Services;

public interface IMainBranchCheckService
{
    /// <summary>
    /// Checks the workspace's default branch for code that bypassed ShipMate and saves what was found. A workspace whose
    /// branch isn't watched (no repository, archived, suspended or never locked) is left alone.
    /// </summary>
    /// <returns>The check to run again a little later (see <see cref="IDirectPushDetector.CheckMainAsync"/>), or null.</returns>
    Task<MainCheck?> CheckAsync(MainCheck check);

    /// <summary>
    /// Queues a check for every watched workspace linked to the repository GitHub reported about. Each has a bookmark of
    /// its own. Returns how many were queued.
    /// </summary>
    Task<int> QueueForRepositoryAsync(
        long? installationId, string owner, string name, MainCheckTrigger trigger, string? before = null);
}
