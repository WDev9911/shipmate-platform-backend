using ShipMate.Domain.Entities;

namespace ShipMate.Application.Interfaces.Repositories;

public interface IVerificationChecklistRepository
{
    // Saved with whatever else is tracked in the request, so a snapshot and its list are written together.
    Task AddAsync(VerificationChecklist checklist);

    /// <summary>The list of one version, with its items, its features, their confirmations and the features of its snapshot. Tracked, so it can be edited.</summary>
    Task<VerificationChecklist?> GetByVersionAsync(Guid workspaceId, int snapshotVersion);

    /// <summary>
    /// The list of one version with its items, features, confirmations and the features of its snapshot, read fresh and not tracked: what the database holds right now,
    /// even when this request already loaded the list. For readers that must not act on a stale answer.
    /// </summary>
    Task<VerificationChecklist?> GetCurrentByVersionAsync(Guid workspaceId, int snapshotVersion);

    /// <summary>The workspace's lists, newest version first, with their items.</summary>
    Task<List<VerificationChecklist>> GetByWorkspaceIdAsync(Guid workspaceId);

    /// <summary>The newest version that has a list; 0 when there is none.</summary>
    Task<int> GetLatestVersionAsync(Guid workspaceId);

    Task<bool> SaveChangesAsync();
}
