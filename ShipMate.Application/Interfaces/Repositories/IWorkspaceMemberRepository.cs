using ShipMate.Domain.Entities;

namespace ShipMate.Application.Interfaces.Repositories;

public interface IWorkspaceMemberRepository
{
    Task<WorkspaceMember?> GetByWorkspaceAndUserIdAsync(Guid workspaceId, Guid userId);

    /// <summary>One membership row of the workspace, by its own id, whatever its status.</summary>
    Task<WorkspaceMember?> GetByIdAsync(Guid workspaceId, Guid memberId);
    Task<List<WorkspaceMember>> GetByWorkspaceIdAsync(Guid workspaceId);

    /// <summary>The members with their accounts, read fresh and not tracked: who is in the team right now.</summary>
    Task<List<WorkspaceMember>> GetCurrentByWorkspaceIdAsync(Guid workspaceId);


    /// <summary>Pending (Invited) memberships for a user, across all workspaces, with Workspace loaded.</summary>
    Task<List<WorkspaceMember>> GetPendingInvitationsByUserIdAsync(Guid userId);
    Task AddAsync(WorkspaceMember member);
    void Update(WorkspaceMember member);
}
