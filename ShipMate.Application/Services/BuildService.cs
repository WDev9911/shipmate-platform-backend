using ShipMate.Application.DTOs.Build;
using ShipMate.Application.DTOs.Common;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Domain.Common;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Domain.Policies;

namespace ShipMate.Application.Services;

public class BuildService : IBuildService
{
    private readonly IWorkspaceAccessGuard _workspaceAccessGuard;
    private readonly IWorkspaceRepository _workspaceRepository;
    private readonly IProductDefinitionRepository _productDefinitionRepository;
    private readonly IFeatureAssignmentRepository _assignmentRepository;
    private readonly IBuildSubmissionRepository _submissionRepository;
    private readonly IGitHubAppService _gitHubAppService;
    private readonly IAuditTrail _auditTrail;
    private readonly IDirectPushDetector _directPushDetector;
    private readonly IBuildAnalysisQueue _analysisQueue;
    private readonly IGitHubWebhookQueue _gitHubQueue;
    private readonly IDriftAlertRepository _alertRepository;
    private readonly IVerificationNeedsFixRepository _needsFixRepository;
    private readonly IWorkspaceNotifier _notifier;

    public BuildService(
        IWorkspaceAccessGuard workspaceAccessGuard,
        IWorkspaceRepository workspaceRepository,
        IProductDefinitionRepository productDefinitionRepository,
        IFeatureAssignmentRepository assignmentRepository,
        IBuildSubmissionRepository submissionRepository,
        IGitHubAppService gitHubAppService,
        IAuditTrail auditTrail,
        IDirectPushDetector directPushDetector,
        IBuildAnalysisQueue analysisQueue,
        IGitHubWebhookQueue gitHubQueue,
        IDriftAlertRepository alertRepository,
        IVerificationNeedsFixRepository needsFixRepository,
        IWorkspaceNotifier notifier)
    {
        _notifier = notifier;
        _needsFixRepository = needsFixRepository;
        _workspaceAccessGuard = workspaceAccessGuard;
        _workspaceRepository = workspaceRepository;
        _productDefinitionRepository = productDefinitionRepository;
        _assignmentRepository = assignmentRepository;
        _submissionRepository = submissionRepository;
        _gitHubAppService = gitHubAppService;
        _auditTrail = auditTrail;
        _directPushDetector = directPushDetector;
        _analysisQueue = analysisQueue;
        _gitHubQueue = gitHubQueue;
        _alertRepository = alertRepository;
    }

    public async Task<PagedResult<BuildSubmissionListItemDto>> GetSubmissionsAsync(
        Guid userId, Guid workspaceId, BuildSubmissionQuery query)
    {
        await _workspaceAccessGuard.GetWorkspaceAsMemberAsync(userId, workspaceId);

        var (items, total) = await _submissionRepository.GetPagedAsync(workspaceId, query);
        return new PagedResult<BuildSubmissionListItemDto>
        {
            Items = items,
            TotalCount = total,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<BuildSubmissionDto> GetSubmissionAsync(Guid userId, Guid workspaceId, Guid submissionId)
    {
        await _workspaceAccessGuard.GetWorkspaceAsMemberAsync(userId, workspaceId);

        var submission = await _submissionRepository.GetByIdAsync(submissionId);
        if (submission is null || submission.WorkspaceId != workspaceId)
        {
            throw new NotFoundException("Build submission", submissionId);
        }

        return BuildSubmissionDto.From(submission,
            await _alertRepository.IsOverriddenBySubmitterAsync(submission.Id, submission.SubmittedByUserId));
    }

    public async Task<BuildSubmissionDto> SubmitAsync(Guid userId, Guid workspaceId, SubmitBuildRequest request)
    {
        var workspace = await _workspaceAccessGuard.GetWritableWorkspaceAsMemberAsync(userId, workspaceId);

        if (string.IsNullOrEmpty(workspace.GitHubRepoOwner) || string.IsNullOrEmpty(workspace.GitHubRepoName)
            || workspace.GitHubInstallationId is null)
        {
            throw new WorkspaceRepoNotLinkedException();
        }

        await EnsureGovernanceIsActiveAsync(workspace);

        switch (BuildBranchPolicy.Classify(request.BranchName))
        {
            case BuildBranchKind.Protected:
                throw new ProtectedBranchSubmitException();
            case BuildBranchKind.Hotfix:
                throw new HotfixNotSupportedException();
            case BuildBranchKind.Invalid:
                throw new InvalidFeatureIdException();
        }

        // The branch tells which feature it is: it must be the one ShipMate registered when the feature was taken.
        var assignments = await _assignmentRepository.GetByWorkspaceIdAsync(workspaceId);
        var assignment = assignments
            .Where(a => a.BranchName == request.BranchName)
            .OrderBy(a => a.ReleasedAt is not null)
            .FirstOrDefault()
            ?? throw new InvalidFeatureIdException();
        var featureId = assignment.FeatureId;

        var snapshot = await _productDefinitionRepository.GetLatestSnapshotAsync(workspaceId)
            ?? throw new NotFoundException("MVP snapshot", workspaceId);

        var feature = snapshot.Features.FirstOrDefault(f => f.FeatureId == featureId)
            ?? throw new InvalidFeatureIdException();

        if (feature.Status == SnapshotFeatureStatus.Replaced)
        {
            throw new FeatureReplacedException();
        }

        if (feature.Status == SnapshotFeatureStatus.Backup)
        {
            throw new FeatureIsBackupException();
        }

        if (assignment.ReleasedAt is not null)
        {
            throw new FeatureNotAssignedException();
        }

        if (assignment.AssignedUserId != userId)
        {
            throw new FeatureAssignedToOtherException();
        }

        var stagingBranch = BuildBranchPolicy.StagingBranchFor(request.BranchName);
        // Taken before the head is read: a push recorded after this is about a newer commit.
        var startedAt = DateTime.UtcNow;
        var stagingHead = await GetStagingHeadAsync(workspace, stagingBranch);
        if (!string.Equals(stagingHead, request.CommitSha, StringComparison.OrdinalIgnoreCase))
        {
            throw new CommitNotInStagingException();
        }

        await EnsureThereIsCodeAsync(workspace, assignment, stagingHead!);

        // Safety net for repos GitHub can't lock: code pushed to the feature branch around ShipMate is written to the
        // audit trail, saved with this submit.
        await _directPushDetector.DetectAsync(workspace, assignment);

        var submission = new BuildSubmission
        {
            WorkspaceId = workspaceId,
            FeatureId = featureId,
            SubmittedByUserId = userId,
            StagingBranch = stagingBranch,
            HeadSha = stagingHead!,
            SnapshotVersion = snapshot.Version
        };
        // Only the newest commit of a feature is analysed: older submits still waiting are replaced.
        foreach (var older in await _submissionRepository.GetAnalyzingAsync(workspaceId, featureId))
        {
            older.Status = BuildSubmissionStatus.Superseded;
        }

        await _submissionRepository.AddAsync(submission);
        await _submissionRepository.SaveChangesAsync();
        _analysisQueue.Enqueue(submission.Id, featureId);

        // The default branch is checked by the GitHub worker, the only place that checks it: run here as well, a check
        // started by a webhook in the same moment could record the same commits a second time.
        _gitHubQueue.Enqueue(new MainCheck(workspaceId, MainCheckTrigger.Submit));
        // Whatever kept an earlier push from being submitted no longer matters. After the save: from then on a late
        // webhook can't write it again for this commit.
        await _assignmentRepository.ClearAutoSubmitIssueAsync(assignment.Id, request.CommitSha, startedAt);
        await _notifier.PublishAsync(workspaceId, WorkspaceEvents.SubmissionCreated, new { submissionId = submission.Id, featureId });

        return BuildSubmissionDto.From(submission);
    }

    // A branch with nothing of its own would be judged in scope and approved: a feature "done" with no code written.
    // One approved before may be submitted again, because its code is in the main branch by then. Only by the holder who got
    // the approval: someone taking over after them starts on an empty branch of their own.
    private async Task EnsureThereIsCodeAsync(Workspace workspace, FeatureAssignment assignment, string headSha)
    {
        if (assignment.LastApprovedSha is not null)
        {
            return;
        }

        var installationId = workspace.GitHubInstallationId!.Value;
        var owner = workspace.GitHubRepoOwner!;
        var repo = workspace.GitHubRepoName!;
        var defaultBranch = await _gitHubAppService.GetDefaultBranchAsync(installationId, owner, repo);
        // No answer is not "empty": the analysis reports that failure itself.
        var comparison = await _gitHubAppService.CompareAsync(installationId, owner, repo, defaultBranch, headSha);
        if (comparison is { Files.Count: 0, Truncated: false }
            && !await IsLeftOverOfMergedWorkAsync(workspace, assignment, defaultBranch))
        {
            throw new NothingToSubmitException();
        }
    }

    // A feature approved, merged and then left unfinished by its holder: the next one has nothing to add to reach
    // approval again, as long as the code that was approved really is in the default branch.
    private async Task<bool> IsLeftOverOfMergedWorkAsync(Workspace workspace, FeatureAssignment assignment, string defaultBranch)
    {
        var featureId = assignment.FeatureId;
        var newest = await _submissionRepository.GetLatestAsync(assignment.WorkspaceId, featureId);
        if (newest is null || newest.Status == BuildSubmissionStatus.Approved)
        {
            return false;
        }

        var approval = (await _submissionRepository.GetLatestApprovalPerFeatureAsync(assignment.WorkspaceId))
            .FirstOrDefault(a => a.FeatureId == featureId);
        if (approval?.ApprovedSha is not { } sha)
        {
            return false;
        }

        // Code reported as not working needs a change: approving it again unchanged would leave the report behind.
        if ((await _needsFixRepository.GetByWorkspaceIdAsync(assignment.WorkspaceId))
            .Any(r => r.FeatureId == featureId && r.IsActiveFor(sha)))
        {
            return false;
        }

        return await DefaultBranchCode.HoldsAsync(
            _gitHubAppService, workspace.GitHubInstallationId!.Value, workspace.GitHubRepoOwner!,
            workspace.GitHubRepoName!, defaultBranch, sha);
    }

    // A suspended workspace is checked again on every submit: once the App is installed again the flag clears itself.
    private async Task EnsureGovernanceIsActiveAsync(Workspace workspace)
    {
        if (workspace.GovernanceSuspendedAt is null)
        {
            return;
        }

        var installation = await _gitHubAppService.FindInstallationAsync(
            workspace.GitHubRepoOwner!, workspace.GitHubRepoName!);
        if (installation is null)
        {
            throw new GovernanceSuspendedException();
        }

        workspace.GovernanceSuspendedAt = null;
        workspace.GovernanceSuspendedReason = null;
        workspace.GitHubInstallationId = installation.Id;
        workspace.GitHubRepoIsOrganization = installation.IsOrganization;
        workspace.UpdatedAt = DateTime.UtcNow;
        _workspaceRepository.Update(workspace);
        await _workspaceRepository.SaveChangesAsync();
    }

    // Reading the staging branch is where an uninstalled App shows up: GitHub no longer hands out a token for it.
    private async Task<string?> GetStagingHeadAsync(Workspace workspace, string stagingBranch)
    {
        try
        {
            return await _gitHubAppService.GetBranchHeadShaAsync(
                workspace.GitHubInstallationId!.Value, workspace.GitHubRepoOwner!, workspace.GitHubRepoName!, stagingBranch);
        }
        catch (GitHubAppUninstalledException)
        {
            await _auditTrail.AppendAsync(workspace.Id, AuditTypes.SystemAlert, null, new
            {
                reason = Workspace.AppUninstalledReason,
                repository = $"{workspace.GitHubRepoOwner}/{workspace.GitHubRepoName}"
            });

            workspace.GovernanceSuspendedAt = DateTime.UtcNow;
            workspace.GovernanceSuspendedReason = Workspace.AppUninstalledReason;
            workspace.UpdatedAt = DateTime.UtcNow;
            _workspaceRepository.Update(workspace);
            await _workspaceRepository.SaveChangesAsync();

            throw new GovernanceSuspendedException();
        }
    }
}
