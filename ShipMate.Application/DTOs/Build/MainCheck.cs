namespace ShipMate.Application.DTOs.Build;

/// <summary>What asked for a check of the default branch. It decides where the very first check starts.</summary>
public enum MainCheckTrigger
{
    // A submit from the web or from a push to a staging branch.
    Submit,
    // GitHub reported a push to the default branch.
    Push,
    // GitHub reported a pull request merged into the default branch.
    PullRequest
}

/// <summary>A check of what reached a workspace's default branch, run in the background by the GitHub worker.</summary>
/// <param name="Before">For a push, the head of the default branch just before it.</param>
/// <param name="IsRetry">The second look at commits GitHub had not linked to a pull request yet. It records what it finds.</param>
/// <param name="HeadSha">On a retry, the head of the default branch the first look saw: the retry goes no further.</param>
public record MainCheck(
    Guid WorkspaceId, MainCheckTrigger Trigger, string? Before = null, bool IsRetry = false, string? HeadSha = null);
