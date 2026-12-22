using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;

namespace ShipMate.Application.Services;

public class WorkspaceAccessGuard : IWorkspaceAccessGuard
{
    private readonly IWorkspaceRepository _workspaceRepository;
    private readonly IWorkspaceMemberRepository _workspaceMemberRepository;

    public WorkspaceAccessGuard(
        IWorkspaceRepository workspaceRepository,
        IWorkspaceMemberRepository workspaceMemberRepository)
    {
        _workspaceRepository = workspaceRepository;
        _workspaceMemberRepository = workspaceMemberRepository;
    }

    public async Task<Workspace> GetWorkspaceAsMemberAsync(Guid userId, Guid workspaceId)
    {
        var (workspace, _) = await GetWorkspaceWithMembershipOrThrow(userId, workspaceId);
        return workspace;
    }

    public async Task<Workspace> GetWorkspaceAsManagerAsync(Guid userId, Guid workspaceId)
    {
        var (workspace, membership) = await GetWorkspaceWithMembershipOrThrow(userId, workspaceId);

        if (membership.Role != WorkspaceMemberRole.Manager)
        {
            throw new WorkspacePermissionDeniedException();
        }

        return workspace;
    }

    // Checked after access, so an outsider still can't tell an archived workspace from one that doesn't exist.
    public async Task<Workspace> GetWritableWorkspaceAsMemberAsync(Guid userId, Guid workspaceId) =>
        ThrowIfArchived(await GetWorkspaceAsMemberAsync(userId, workspaceId));

    public async Task<Workspace> GetWritableWorkspaceAsManagerAsync(Guid userId, Guid workspaceId) =>
        ThrowIfArchived(await GetWorkspaceAsManagerAsync(userId, workspaceId));

    private static Workspace ThrowIfArchived(Workspace workspace) =>
        workspace.Status == WorkspaceStatus.Archived ? throw new WorkspaceArchivedException() : workspace;

    // Access to a workspace (view or manage) requires active membership — not just being the
    // original owner. "Not found" covers both "doesn't exist" and "you're not a member",
    // so a user can't probe for workspaces they're not part of.
    private async Task<(Workspace Workspace, WorkspaceMember Membership)> GetWorkspaceWithMembershipOrThrow(
        Guid userId, Guid workspaceId)
    {
        var workspace = await _workspaceRepository.GetByIdAsync(workspaceId);
        var membership = await _workspaceMemberRepository.GetByWorkspaceAndUserIdAsync(workspaceId, userId);

        // An administrator account never gets into a workspace, whatever the data says (an old row, an edited account).
        if (workspace is null || membership is null || membership.Status != WorkspaceMemberStatus.Active
            || membership.User is { Role: UserRole.Administrator })
        {
            throw new NotFoundException("Workspace", workspaceId);
        }

        return (workspace, membership);
    }
}
