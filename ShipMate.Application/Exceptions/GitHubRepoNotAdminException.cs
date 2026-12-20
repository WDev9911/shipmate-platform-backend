namespace ShipMate.Application.Exceptions;

public class GitHubRepoNotAdminException : AppException
{
    public override string ErrorCode => "GITHUB_REPO_NOT_ADMIN";
    public override int StatusCode => 403;

    public GitHubRepoNotAdminException()
        : base("Only an admin of this GitHub repository can link it. Ask the repository owner to make you an admin, or link another repository.")
    {
    }
}
