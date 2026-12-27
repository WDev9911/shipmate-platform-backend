using ShipMate.Application.Interfaces.Services;

namespace ShipMate.Application.Services;

/// <summary>Whether a commit's code is in the default branch, shared by everything that asks.</summary>
internal static class DefaultBranchCode
{
    public static async Task<bool> HoldsAsync(
        IGitHubAppService app, long installationId, string owner, string repo, string defaultBranch, string sha)
    {
        // What the commit has that the default branch doesn't; nothing means it is already in there.
        var ahead = await app.CompareAsync(installationId, owner, repo, defaultBranch, sha);
        if (ahead is null)
        {
            return false;
        }

        if (ahead is { Truncated: false, CommitMessages.Count: 0 })
        {
            return true;
        }

        // A squash or rebase merge leaves other commits behind than this one, but the pull request still says it went in.
        var pulls = await app.GetMergedPullRequestsOfCommitAsync(installationId, owner, repo, sha);
        return pulls.Any(p => p.BaseRef == defaultBranch);
    }
}
