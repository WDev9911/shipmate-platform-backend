namespace ShipMate.Application.Exceptions;

public class GitHubSwitchBlockedByLinkedWorkspacesException : AppException
{
    public override string ErrorCode => "GITHUB_SWITCH_BLOCKED_BY_LINKED_WORKSPACES";
    public override int StatusCode => 409;

    public GitHubSwitchBlockedByLinkedWorkspacesException()
        : base("You are a member of a workspace, and members get access to its repository through their GitHub account. Leave the workspace before linking a different GitHub account.")
    {
    }
}
