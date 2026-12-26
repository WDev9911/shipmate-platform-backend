using Microsoft.Extensions.Logging;
using ShipMate.Application.DTOs.Build;
using ShipMate.Application.Interfaces.Services;

namespace ShipMate.Application.Services;

/// <summary>
/// Checks the default branch when a pull request is merged into it. GitHub reports the push of that merge as well, which
/// is checked the same way; the second check finds the bookmark already past the merge and records nothing twice.
/// </summary>
public class GitHubPullRequestHandler : IGitHubPullRequestHandler
{
    private readonly IMainBranchCheckService _mainBranchChecks;
    private readonly ILogger<GitHubPullRequestHandler> _logger;

    public GitHubPullRequestHandler(IMainBranchCheckService mainBranchChecks, ILogger<GitHubPullRequestHandler> logger)
    {
        _mainBranchChecks = mainBranchChecks;
        _logger = logger;
    }

    public async Task HandleAsync(GitHubPullRequestEvent pullRequest, string? deliveryId)
    {
        var defaultBranch = pullRequest.Repository.DefaultBranch;
        var mergedIntoDefaultBranch = pullRequest.Action == "closed" && pullRequest.PullRequest.Merged
            && defaultBranch.Length > 0 && pullRequest.PullRequest.Base.Ref == defaultBranch;
        if (!mergedIntoDefaultBranch)
        {
            _logger.LogDebug("GitHub delivery {DeliveryId}: pull request #{Number} {Action}, nothing reached the default branch.",
                deliveryId, pullRequest.PullRequest.Number, pullRequest.Action);
            return;
        }

        var queued = await _mainBranchChecks.QueueForRepositoryAsync(pullRequest.Installation?.Id,
            pullRequest.Repository.Owner.Login, pullRequest.Repository.Name, MainCheckTrigger.PullRequest);
        _logger.LogInformation("GitHub delivery {DeliveryId}: pull request #{Number} merged, {Count} workspace(s) to check.",
            deliveryId, pullRequest.PullRequest.Number, queued);
    }
}
