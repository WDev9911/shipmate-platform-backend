using ShipMate.Application.DTOs.ProductDefinitions;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Domain.Common;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Domain.Policies;

namespace ShipMate.Application.Services;

public class FeatureAssignmentService : IFeatureAssignmentService
{
    private readonly IProductDefinitionRepository _productDefinitionRepository;
    private readonly IFeatureAssignmentRepository _assignmentRepository;
    private readonly IWorkspaceMemberRepository _workspaceMemberRepository;
    private readonly IWorkspaceAccessGuard _workspaceAccessGuard;
    private readonly IGitHubAppService _gitHubAppService;
    private readonly IWorkspaceNotifier _notifier;
    private readonly IBuildSubmissionRepository _submissionRepository;
    private readonly IDriftAlertRepository _alertRepository;
    private readonly IVerificationChecklistRepository _checklistRepository;
    private readonly IShipCardRepository _shipCardRepository;
    private readonly IAuditTrail _auditTrail;
    private readonly IVerificationNeedsFixRepository _needsFixRepository;

    public FeatureAssignmentService(
        IProductDefinitionRepository productDefinitionRepository,
        IFeatureAssignmentRepository assignmentRepository,
        IWorkspaceMemberRepository workspaceMemberRepository,
        IWorkspaceAccessGuard workspaceAccessGuard,
        IGitHubAppService gitHubAppService,
        IWorkspaceNotifier notifier,
        IBuildSubmissionRepository submissionRepository,
        IDriftAlertRepository alertRepository,
        IVerificationChecklistRepository checklistRepository,
        IShipCardRepository shipCardRepository,
        IAuditTrail auditTrail,
        IVerificationNeedsFixRepository needsFixRepository)
    {
        _productDefinitionRepository = productDefinitionRepository;
        _assignmentRepository = assignmentRepository;
        _workspaceMemberRepository = workspaceMemberRepository;
        _workspaceAccessGuard = workspaceAccessGuard;
        _gitHubAppService = gitHubAppService;
        _notifier = notifier;
        _submissionRepository = submissionRepository;
        _alertRepository = alertRepository;
        _checklistRepository = checklistRepository;
        _shipCardRepository = shipCardRepository;
        _auditTrail = auditTrail;
        _needsFixRepository = needsFixRepository;
    }

    public async Task<List<FeatureAssignmentOverviewDto>> GetOverviewAsync(Guid userId, Guid workspaceId)
    {
        await _workspaceAccessGuard.GetWorkspaceAsMemberAsync(userId, workspaceId);

        var snapshot = await GetSnapshotOrThrow(workspaceId);
        var members = await GetActiveMembers(workspaceId);
        var assignments = (await _assignmentRepository.GetByWorkspaceIdAsync(workspaceId))
            .Where(a => a.ReleasedAt is null)
            .ToDictionary(a => a.FeatureId);

        // Three queries for the whole workspace, however many features it has.
        var newestByFeature = (await _submissionRepository.GetLatestPerFeatureAsync(workspaceId))
            .ToDictionary(s => s.FeatureId);
        var approvalByFeature = (await _submissionRepository.GetLatestApprovalPerFeatureAsync(workspaceId))
            .ToDictionary(a => a.FeatureId);
        var alertsByFeature = (await _alertRepository.GetByWorkspaceIdAsync(workspaceId, null))
            .GroupBy(a => a.FeatureId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.CreatedAt).ToList());

        return snapshot.Features
            .Where(f => f.Status != SnapshotFeatureStatus.Replaced)
            .Select(feature => new FeatureAssignmentOverviewDto
            {
                FeatureId = feature.FeatureId,
                Name = feature.Name,
                Layer = feature.Layer,
                Status = feature.Status,
                Complexity = feature.Complexity,
                Assignee = assignments.TryGetValue(feature.FeatureId, out var assignment)
                    ? new FeatureAssigneeDto(assignment.AssignedUserId, assignment.AssignedUser.DisplayName,
                        assignment.BranchName, assignment.BranchCreatedAt is not null)
                    : null,
                QualifiedMembers = members
                    .Where(m => FeatureAssignmentPolicy.IsQualified(m.SkillLevel, feature.Complexity))
                    .Select(m => new QualifiedMemberDto(m.UserId, m.User.DisplayName, m.SkillLevel!.Value))
                    .ToList(),
                Build = BuildProgressOf(
                    newestByFeature.GetValueOrDefault(feature.FeatureId),
                    approvalByFeature.GetValueOrDefault(feature.FeatureId),
                    alertsByFeature.GetValueOrDefault(feature.FeatureId) ?? [],
                    assignments.GetValueOrDefault(feature.FeatureId))
            })
            .ToList();
    }

    /// <param name="alerts">The feature's alerts, newest first.</param>
    private static FeatureBuildProgressDto BuildProgressOf(
        BuildSubmission? newest, ApprovedSubmissionInfo? approval, List<DriftAlert> alerts, FeatureAssignment? holder)
    {
        var openAlert = alerts.FirstOrDefault(a => a.IsOpen);

        return new FeatureBuildProgressDto
        {
            State = FeatureBuildStatePolicy.Evaluate(newest, openAlert is not null, alerts.FirstOrDefault()?.Status),
            LatestSubmissionId = newest?.Id,
            LatestSubmittedAt = newest?.CreatedAt,
            LatestSubmittedByUserId = newest?.SubmittedByUserId,
            AutoSubmitIssue = holder is { AutoSubmitIssueCode: { } code, AutoSubmitIssueSha: { } sha, AutoSubmitIssueAt: { } at }
                ? new AutoSubmitIssueDto(code, sha, at)
                : null,
            FailureCode = newest?.Status == BuildSubmissionStatus.Failed ? newest.FailureCode : null,
            OpenAlertId = openAlert?.Id,
            LastApproval = approval is null
                ? null
                : new FeatureApprovalDto(approval.SubmissionId, approval.ApprovedAt, approval.ApprovedByUserId,
                    approval.ApprovedByName, approval.ApprovedSha)
        };
    }

    public async Task<FeatureAssignmentDto> ClaimAsync(Guid userId, Guid workspaceId, Guid featureId)
    {
        var workspace = await _workspaceAccessGuard.GetWritableWorkspaceAsMemberAsync(userId, workspaceId);

        var snapshot = await GetSnapshotOrThrow(workspaceId);
        var feature = snapshot.Features.FirstOrDefault(f => f.FeatureId == featureId && f.Status != SnapshotFeatureStatus.Replaced)
            ?? throw new NotFoundException("Feature", featureId);

        var member = (await GetActiveMembers(workspaceId)).FirstOrDefault(m => m.UserId == userId)
            ?? throw new NotFoundException("Workspace", workspaceId);

        if (member.SkillLevel is null)
        {
            throw new SkillNotDeclaredException();
        }

        if (!FeatureAssignmentPolicy.IsQualified(member.SkillLevel, feature.Complexity))
        {
            throw new SkillTooLowForFeatureException();
        }

        if (string.IsNullOrWhiteSpace(member.User.GitHubUsername))
        {
            throw new GitHubNotConnectedException(
                "Connect your GitHub account before taking a feature: the branch ShipMate creates for you is named after it.");
        }

        var assignment = new FeatureAssignment
        {
            WorkspaceId = workspaceId,
            FeatureId = featureId,
            AssignedUserId = userId,
            BranchName = FeatureAssignmentPolicy.BranchNameFor(
                featureId, feature.Name, member.User.GitHubUsername, feature.Layer)
        };

        // The same person taking it back gets the same branch: what was approved or already recorded on it still stands.
        var before = (await _assignmentRepository.GetByWorkspaceIdAsync(workspaceId))
            .Where(a => a.FeatureId == featureId && a.ReleasedAt is not null && a.BranchName == assignment.BranchName)
            .MaxBy(a => a.ReleasedAt);
        if (before is not null)
        {
            assignment.LastApprovedSha = before.LastApprovedSha;
            assignment.FlaggedHeadSha = before.FlaggedHeadSha;
        }

        // A backup feature becomes locked in the same version once someone takes it, and the hash follows.
        var wasBackup = feature.Status == SnapshotFeatureStatus.Backup;
        VerificationChecklist? checklist = null;
        VerificationFeatureAssignment? toVerify = null;
        if (wasBackup)
        {
            var sealedHash = snapshot.Hash;
            feature.Status = SnapshotFeatureStatus.Locked;
            snapshot.Hash = MvpSnapshotHasher.Compute(snapshot);
            await _auditTrail.AppendAsync(workspaceId, AuditTypes.BackupClaimed, userId, new
            {
                featureId,
                featureName = feature.Name,
                snapshotVersion = snapshot.Version,
                oldHash = sealedHash,
                newHash = snapshot.Hash
            });

            // VERIFY listed the locked features only, so this one joins now. A shipped list is history and stays.
            if (!await _shipCardRepository.ExistsAsync(workspaceId, snapshot.Version))
            {
                checklist = await _checklistRepository.GetByVersionAsync(workspaceId, snapshot.Version);
                toVerify = checklist?.AddUnsorted(featureId);
            }
        }

        // Saves the claim together with everything changed above.
        if (!await _assignmentRepository.TryAddAsync(assignment))
        {
            if (wasBackup)
            {
                feature.Status = SnapshotFeatureStatus.Backup;
                snapshot.Hash = MvpSnapshotHasher.Compute(snapshot);
            }

            if (toVerify is not null)
            {
                checklist!.Assignments.Remove(toVerify);
            }

            throw new FeatureAlreadyAssignedException();
        }

        // The claim is already won; a branch GitHub refuses now can be retried, so it never undoes the claim.
        try
        {
            if (HasLinkedRepo(workspace))
            {
                try
                {
                    await CreateBranchAsync(workspace, assignment);
                }
                catch (AppException ex) when (ex is GitHubBranchCreationFailedException or GitHubAppUninstalledException)
                {
                }
            }
        }
        finally
        {
            // After the branch, so whoever reads again sees whether it was created; sent even when that failed unexpectedly.
            await _notifier.PublishAsync(workspaceId, WorkspaceEvents.FeatureClaimed, new { featureId, claimedBy = userId });
            if (wasBackup)
            {
                await NotifyBackupClaimedAsync(workspaceId, snapshot, feature, userId);
            }
        }

        return ToDto(assignment);
    }

    // The backup feature is taken, so those whose own feature waited on it can move on.
    private async Task NotifyBackupClaimedAsync(Guid workspaceId, MvpSnapshot snapshot, SnapshotFeature feature, Guid claimedBy)
    {
        var waiting = MvpSnapshotEvolution.DependentsOf(snapshot, feature.FeatureId).ToHashSet();
        var holders = (await _assignmentRepository.GetByWorkspaceIdAsync(workspaceId))
            .Where(a => a.ReleasedAt is null && waiting.Contains(a.FeatureId) && a.AssignedUserId != claimedBy)
            .Select(a => a.AssignedUserId);

        await _notifier.PublishToUsersAsync(holders, WorkspaceEvents.BackupFeatureClaimed, new
        {
            workspaceId,
            featureId = feature.FeatureId,
            featureName = feature.Name,
            claimedBy
        });
    }

    public async Task<FeatureAssignmentDto> RetryBranchAsync(Guid userId, Guid workspaceId, Guid featureId)
    {
        var workspace = await _workspaceAccessGuard.GetWritableWorkspaceAsMemberAsync(userId, workspaceId);

        var assignment = (await _assignmentRepository.GetByWorkspaceIdAsync(workspaceId))
            .FirstOrDefault(a => a.FeatureId == featureId && a.AssignedUserId == userId && a.ReleasedAt is null)
            ?? throw new NotFoundException("Feature assignment", featureId);

        if (assignment.BranchCreatedAt is null)
        {
            if (!HasLinkedRepo(workspace))
            {
                throw new WorkspaceRepoNotLinkedException();
            }

            await CreateBranchAsync(workspace, assignment);
        }

        return ToDto(assignment);
    }

    // No GitHub call: the branch stays, so the same developer can take the feature back and carry on. Whoever else
    // takes it starts a branch of their own. Open alerts and running analyses stay as they are.
    public async Task ReleaseAsync(Guid userId, Guid workspaceId, Guid featureId)
    {
        await _workspaceAccessGuard.GetWritableWorkspaceAsMemberAsync(userId, workspaceId);

        var assignment = (await _assignmentRepository.GetByWorkspaceIdAsync(workspaceId))
            .FirstOrDefault(a => a.FeatureId == featureId && a.AssignedUserId == userId && a.ReleasedAt is null)
            ?? throw new NotFeatureHolderException();

        // Approved work still has to reach main, which only its holder is told to do. A "not working" report about
        // that code opens it up again, and then someone else may take over.
        var latest = await _submissionRepository.GetLatestAsync(workspaceId, featureId);
        if (latest?.Status == BuildSubmissionStatus.Approved
            && !(await _needsFixRepository.GetByWorkspaceIdAsync(workspaceId))
                .Any(r => r.FeatureId == featureId && r.IsActiveFor(latest.ApprovedSha)))
        {
            throw new FeatureAlreadyApprovedException();
        }

        assignment.ReleasedAt = DateTime.UtcNow;
        await _auditTrail.AppendAsync(workspaceId, AuditTypes.FeatureReleased, userId,
            new { memberUserId = userId, featureIds = new List<Guid> { featureId } });
        await _assignmentRepository.SaveChangesAsync();

        await _notifier.PublishAsync(workspaceId, WorkspaceEvents.FeatureReleased, new
        {
            featureId,
            releasedBy = userId
        });
    }

    // The Bot creates the branch and locks it right away, so the developer can only reach it through ShipMate.
    // BranchCreatedAt is set only once both are done, so a retry repeats the whole step.
    private async Task CreateBranchAsync(Workspace workspace, FeatureAssignment assignment)
    {
        await _gitHubAppService.CreateProtectedBranchAsync(
            workspace.GitHubInstallationId!.Value, workspace.GitHubRepoIsOrganization,
            workspace.GitHubRepoOwner!, workspace.GitHubRepoName!, assignment.BranchName);

        assignment.BranchCreatedAt = DateTime.UtcNow;
        await _assignmentRepository.SaveChangesAsync();
    }

    // A repo linked before the App existed has no installation; linking it again fills it in.
    private static bool HasLinkedRepo(Workspace workspace) =>
        !string.IsNullOrEmpty(workspace.GitHubRepoOwner) && !string.IsNullOrEmpty(workspace.GitHubRepoName)
        && workspace.GitHubInstallationId is not null;

    private static FeatureAssignmentDto ToDto(FeatureAssignment assignment) => new()
    {
        FeatureId = assignment.FeatureId,
        AssignedUserId = assignment.AssignedUserId,
        BranchName = assignment.BranchName,
        BranchCreated = assignment.BranchCreatedAt is not null
    };

    private async Task<MvpSnapshot> GetSnapshotOrThrow(Guid workspaceId) =>
        await _productDefinitionRepository.GetLatestSnapshotAsync(workspaceId)
            ?? throw new NotFoundException("MVP snapshot", workspaceId);

    private async Task<List<WorkspaceMember>> GetActiveMembers(Guid workspaceId) =>
        (await _workspaceMemberRepository.GetByWorkspaceIdAsync(workspaceId))
            .Where(m => m.Status == WorkspaceMemberStatus.Active)
            .ToList();
}
