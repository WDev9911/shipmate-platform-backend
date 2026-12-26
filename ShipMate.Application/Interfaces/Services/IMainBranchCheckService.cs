using ShipMate.Application.DTOs.Build;

namespace ShipMate.Application.Interfaces.Services;

public interface IMainBranchCheckService
{
    /// <summary>
    /// Checks the workspace's default branch for code that bypassed ShipMate and saves what was found. A workspace whose
    /// branch isn't watched (no repository, archived, suspended or never locked) is left alone.
    /// </summary>
    Task CheckAsync(MainCheck check);
}
