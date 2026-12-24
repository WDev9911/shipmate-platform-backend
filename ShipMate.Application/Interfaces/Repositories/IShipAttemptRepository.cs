using ShipMate.Domain.Entities;

namespace ShipMate.Application.Interfaces.Repositories;

public interface IShipAttemptRepository
{
    Task AddAsync(ShipAttempt attempt);
    Task<ShipAttempt?> GetByIdAsync(Guid workspaceId, Guid attemptId);

    /// <summary>The workspace's most recent finished attempts, newest first.</summary>
    Task<List<ShipAttempt>> GetRecentAsync(Guid workspaceId, int limit);

    /// <summary>When each attempt of the workspace made after <paramref name="since"/> was started.</summary>
    Task<List<DateTime>> GetStartTimesSinceAsync(Guid workspaceId, DateTime since);

    /// <summary>
    /// Runs <paramref name="work"/> holding a lock on the workspace, and commits what it saved. Attempts sent at the
    /// same time take turns, so each one sees the ones counted before it.
    /// </summary>
    Task RunLockedAsync(Guid workspaceId, Func<Task> work);

    Task<bool> SaveChangesAsync();
}
