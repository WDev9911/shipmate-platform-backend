using ShipMate.Domain.Enums;

namespace ShipMate.Application.DTOs.Workspaces;

// One row of "my workspaces": the workspace and what it is to the caller. Not on WorkspaceDto, which the edit APIs return too.
public class MyWorkspaceDto : WorkspaceDto
{
    public WorkspaceMemberRole MyRole { get; set; }

    public WorkspaceStage CurrentStage { get; set; }

    // Both null before the first Lock.
    public int? LockedFeatures { get; set; }
    public int? ApprovedFeatures { get; set; }
}
