using ShipMate.Domain.Entities;

namespace ShipMate.Application.Interfaces.Repositories;

public interface IWorkspaceMemberRepository
{
    Task<WorkspaceMember?> GetByWorkspaceAndUserIdAsync(Guid workspaceId, Guid userId);
    Task<List<WorkspaceMember>> GetByWorkspaceIdAsync(Guid workspaceId);

    /// <summary>The members with their accounts, read fresh and not tracked: who is in the team right now.</summary>
    Task<List<WorkspaceMember>> GetCurrentByWorkspaceIdAsync(Guid workspaceId);


    /// <summary>Pending (Invited) memberships for a user, across all workspaces, with Workspace loaded.</summary>
    Task<List<WorkspaceMember>> GetPendingInvitationsByUserIdAsync(Guid userId);
    Task AddAsync(WorkspaceMember member);
    void Update(WorkspaceMember member);
}
