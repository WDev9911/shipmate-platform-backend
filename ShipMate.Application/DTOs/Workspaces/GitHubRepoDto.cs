namespace ShipMate.Application.DTOs.Workspaces;

public class GitHubRepoDto
{
    public string Owner { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsPrivate { get; set; }
    public string DefaultBranch { get; set; } = string.Empty;

    /// <summary>Only an admin of the repo may link it: the Bot invites every member and sets the rules there.</summary>
    public bool IsAdmin { get; set; }
}
