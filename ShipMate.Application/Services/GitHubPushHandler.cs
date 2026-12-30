using System.Globalization;
using Microsoft.Extensions.Logging;
using ShipMate.Application.DTOs.Build;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Domain.Policies;

namespace ShipMate.Application.Services;

/// <summary>
/// Handles a push GitHub reported. A push to the default branch has the branch checked for code that bypassed ShipMate.
/// A push to a staging branch becomes a submit by the developer who holds the feature: only a push that is surely
/// theirs and brings something new gets that far, and the submit then checks everything a submit from the web does.
/// </summary>
public class GitHubPushHandler : IGitHubPushHandler
{
    private const string BranchRefPrefix = "refs/heads/";

    private readonly IFeatureAssignmentRepository _assignmentRepository;
    private readonly IBuildSubmissionRepository _submissionRepository;
    private readonly IGitHubAppService _gitHubAppService;
    private readonly IBuildService _buildService;
    private readonly IMainBranchCheckService _mainBranchChecks;
    private readonly ILogger<GitHubPushHandler> _logger;

    public GitHubPushHandler(
        IFeatureAssignmentRepository assignmentRepository, IBuildSubmissionRepository submissionRepository,
        IGitHubAppService gitHubAppService, IBuildService buildService, IMainBranchCheckService mainBranchChecks,
        ILogger<GitHubPushHandler> logger)
    {
        _assignmentRepository = assignmentRepository;
        _submissionRepository = submissionRepository;
        _gitHubAppService = gitHubAppService;
        _buildService = buildService;
        _mainBranchChecks = mainBranchChecks;
        _logger = logger;
    }

    public async Task HandleAsync(GitHubPushEvent push, string? deliveryId)
    {
        if (IsToTheDefaultBranch(push))
        {
            var queued = await _mainBranchChecks.QueueForRepositoryAsync(push.Installation?.Id,
                push.Repository.Owner.Login, push.Repository.Name, MainCheckTrigger.Push, push.Before);
            _logger.LogInformation("GitHub delivery {DeliveryId}: push to the default branch, {Count} workspace(s) to check.",
                deliveryId, queued);
            return;
        }

        // 1. A new commit on a staging branch. The Bot deletes the staging branch after an approval: that is no submit.
        var featureBranch = push.Ref.StartsWith(BranchRefPrefix, StringComparison.Ordinal)
            ? BuildBranchPolicy.FeatureBranchFor(push.Ref[BranchRefPrefix.Length..])
            : null;
        if (push.Deleted || featureBranch is null)
        {
            _logger.LogDebug("GitHub delivery {DeliveryId}: {Ref} is not a new commit on a staging branch.", deliveryId, push.Ref);
            return;
        }

        // 2. A feature someone holds right now.
        var held = await _assignmentRepository.GetHeldByBranchNameAsync(featureBranch);
        if (held.Count == 0)
        {
            Skip(deliveryId, featureBranch, "no feature is held with this branch");
            return;
        }

        // 3. Branch names are unique only within a workspace: the push must come from the repository it is linked to.
        var linked = held.Where(a => IsLinkedTo(a.Workspace, push)).ToList();
        if (linked.Count != 1)
        {
            Skip(deliveryId, featureBranch, linked.Count == 0
                ? $"no workspace is linked to {push.Repository.Owner.Login}/{push.Repository.Name} through this installation"
                : "several workspaces hold this branch of the repository");
            return;
        }

        var assignment = linked[0];

        // 4. Someone who can still use ShipMate.
        if (assignment.AssignedUser.Status != UserStatus.Active)
        {
            Skip(deliveryId, featureBranch, "the developer's account is not active");
            return;
        }

        // 5. Not submitted already: GitHub redelivers, and the developer may have pressed Submit for it too. A failed
        // analysis is the exception, so redelivering is a way to try again. So is one an earlier holder sent in and never
        // got approved: only its sender can approve it.
        var latest = await _submissionRepository.GetLatestAsync(assignment.WorkspaceId, assignment.FeatureId);
        if (latest is not null && latest.Status != BuildSubmissionStatus.Failed
            && (latest.Status == BuildSubmissionStatus.Approved || latest.SubmittedByUserId == assignment.AssignedUserId)
            && string.Equals(latest.HeadSha, push.After, StringComparison.OrdinalIgnoreCase))
        {
            Skip(deliveryId, featureBranch, $"{push.After} is already submitted");
            return;
        }

        // 6. Pushed by that developer: anyone else's push is not theirs to submit, the Bot's included.
        if (push.Sender.Id.ToString(CultureInfo.InvariantCulture) != assignment.AssignedUser.GitHubId)
        {
            Skip(deliveryId, featureBranch, $"pushed by {push.Sender.Login}, not by the developer who holds the feature");
            await RecordAsync(assignment, "PUSHED_BY_OTHER", push);
            return;
        }

        try
        {
            // 7. Code the default branch doesn't have yet. A staging branch made again from the main branch would
            // otherwise be submitted, and its new verdict would replace the approval of a feature already done.
            if (await HasNothingNewAsync(assignment.Workspace, push))
            {
                Skip(deliveryId, featureBranch, $"{push.After} has nothing the default branch doesn't have");
                await RecordAsync(assignment, "NOTHING_TO_SUBMIT", push);
                return;
            }

            await _buildService.SubmitAsync(assignment.AssignedUserId, assignment.WorkspaceId,
                new SubmitBuildRequest { BranchName = featureBranch, CommitSha = push.After });
            _logger.LogInformation("GitHub delivery {DeliveryId}: submitted {Commit} of {Branch}.",
                deliveryId, push.After, featureBranch);
        }
        catch (AppException ex)
        {
            Skip(deliveryId, featureBranch, $"ShipMate refused the submit ({ex.ErrorCode})");
            // A newer push replaced this commit; that one reports for itself.
            if (ex is not CommitNotInStagingException)
            {
                await RecordAsync(assignment, ex.ErrorCode, push);
            }
        }
        catch (NotFoundException ex)
        {
            Skip(deliveryId, featureBranch, ex.Message);
            await RecordAsync(assignment, "NOT_FOUND", push);
        }
    }

    // Deleting the default branch brings no code to check.
    private static bool IsToTheDefaultBranch(GitHubPushEvent push) =>
        !push.Deleted
        && push.Repository.DefaultBranch.Length > 0
        && push.Ref == BranchRefPrefix + push.Repository.DefaultBranch;

    private static bool IsLinkedTo(Workspace workspace, GitHubPushEvent push) =>
        push.Installation is not null
        && workspace.GitHubInstallationId == push.Installation.Id
        && string.Equals(workspace.GitHubRepoOwner, push.Repository.Owner.Login, StringComparison.OrdinalIgnoreCase)
        && string.Equals(workspace.GitHubRepoName, push.Repository.Name, StringComparison.OrdinalIgnoreCase);

    private async Task<bool> HasNothingNewAsync(Workspace workspace, GitHubPushEvent push)
    {
        var installationId = workspace.GitHubInstallationId!.Value;
        var owner = workspace.GitHubRepoOwner!;
        var repo = workspace.GitHubRepoName!;
        var defaultBranch = string.IsNullOrEmpty(push.Repository.DefaultBranch)
            ? await _gitHubAppService.GetDefaultBranchAsync(installationId, owner, repo)
            : push.Repository.DefaultBranch;

        // No answer is not "nothing new": the submit finds out what is wrong and says so.
        var comparison = await _gitHubAppService.CompareAsync(installationId, owner, repo, defaultBranch, push.After);
        return comparison is { Files.Count: 0, Truncated: false };
    }

    // The delivery may have waited while a newer commit was pushed and submitted: an old commit must not report then.
    private async Task RecordAsync(FeatureAssignment assignment, string code, GitHubPushEvent push)
    {
        var workspace = assignment.Workspace;
        string? head;
        try
        {
            head = await _gitHubAppService.GetBranchHeadShaAsync(workspace.GitHubInstallationId!.Value,
                workspace.GitHubRepoOwner!, workspace.GitHubRepoName!, push.Ref[BranchRefPrefix.Length..]);
        }
        catch (AppException ex)
        {
            // Not knowing is not worth a message that may be stale.
            _logger.LogInformation("Not recording {Code} for {Commit}: {ErrorCode}.", code, push.After, ex.ErrorCode);
            return;
        }

        if (string.Equals(head, push.After, StringComparison.OrdinalIgnoreCase))
        {
            await _assignmentRepository.RecordAutoSubmitIssueAsync(
                assignment.Id, assignment.AssignedUserId, code, push.After, DateTime.UtcNow);
        }
    }

    private void Skip(string? deliveryId, string featureBranch, string reason) =>
        _logger.LogInformation("GitHub delivery {DeliveryId}: not submitting {Branch}, {Reason}.", deliveryId, featureBranch, reason);
}
