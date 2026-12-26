namespace ShipMate.Application.DTOs.Build;

/// <summary>A check of what reached a workspace's default branch, run in the background by the GitHub worker.</summary>
public record MainCheck(Guid WorkspaceId);
