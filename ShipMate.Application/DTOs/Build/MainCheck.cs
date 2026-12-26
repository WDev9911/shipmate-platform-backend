namespace ShipMate.Application.DTOs.Build;

/// <summary>A check of what reached a workspace's default branch, run in the background by the GitHub worker.</summary>
/// <param name="IsRetry">The second look at commits GitHub had not linked to a pull request yet. It records what it finds.</param>
/// <param name="HeadSha">On a retry, the head of the default branch the first look saw: the retry goes no further.</param>
public record MainCheck(Guid WorkspaceId, bool IsRetry = false, string? HeadSha = null);
