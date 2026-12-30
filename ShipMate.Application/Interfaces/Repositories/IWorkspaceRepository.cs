using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;

namespace ShipMate.Application.Interfaces.Repositories;

public record MemberWorkspace(Workspace Workspace, WorkspaceMemberRole Role);

/// <summary>What the latest locked version of a workspace shows about its progress.</summary>
/// <param name="NewestOfLocked">The status of the newest submission of each locked feature; null when it has none.</param>
public record WorkspaceStageFacts(Guid WorkspaceId, int Version, bool Shipped, List<BuildSubmissionStatus?> NewestOfLocked);

public interface IWorkspaceRepository
{
    Task<Workspace?> GetByIdAsync(Guid id);

    /// <summary>Read fresh and not tracked: the workspace as the database holds it now, even if this request already loaded it.</summary>
    Task<Workspace?> GetCurrentAsync(Guid id);

    /// <summary>
    /// The workspaces linked to this repository through this installation of the App, owner and name compared ignoring
    /// case. Nothing stops two workspaces from linking the same repository, so there may be several.
    /// </summary>
    Task<List<Workspace>> GetByRepoAsync(long installationId, string owner, string name);

    /// <summary>Workspaces this user is an active member of (includes ones they own), with their role in each.</summary>
    Task<List<MemberWorkspace>> GetByMemberUserIdAsync(Guid userId);

    /// <summary>One entry per workspace that has a locked version.</summary>
    Task<List<WorkspaceStageFacts>> GetStageFactsAsync(IReadOnlyCollection<Guid> workspaceIds);

    /// <summary>The workspaces whose definition is waiting to be locked.</summary>
    Task<List<Guid>> GetReadyForLockIdsAsync(IReadOnlyCollection<Guid> workspaceIds);

    /// <summary>True if this user is an active member of any active workspace.</summary>
    Task<bool> IsActiveMemberOfAnyWorkspaceAsync(Guid userId);
    Task AddAsync(Workspace workspace);
    void Update(Workspace workspace);
    Task<bool> SaveChangesAsync();
}
