using ShipMate.Application.DTOs.Build;
using System.Text.Json;
using AutoMapper;
using ShipMate.Application.DTOs.Workspaces;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Domain.Common;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Domain.Policies;

namespace ShipMate.Application.Services;

public class WorkspaceService : IWorkspaceService
{
    private const string RepoInviteSent = "sent";
    private const string RepoInviteAlreadyHasAccess = "alreadyHasAccess";
    private const string RepoInviteFailed = "failed";
    private const string RepoInviteNoRepo = "noRepo";

    private readonly IWorkspaceRepository _workspaceRepository;
    private readonly IWorkspaceMemberRepository _workspaceMemberRepository;
    private readonly IWorkspaceAccessGuard _workspaceAccessGuard;
    private readonly IProductDefinitionRepository _productDefinitionRepository;
    private readonly IUserRepository _userRepository;
    private readonly IGitHubConnectionRepository _gitHubConnectionRepository;
    private readonly IGitHubOAuthService _gitHubOAuthService;
    private readonly IGitHubAppService _gitHubAppService;
    private readonly IEncryptionService _encryptionService;
    private readonly IEmailSender _emailSender;
    private readonly IWorkspaceNotifier _notifier;
    private readonly IAuditTrail _auditTrail;
    private readonly IFeatureAssignmentRepository _assignmentRepository;
    private readonly IPlatformSettingsRepository _platformSettingsRepository;
    private readonly IMapper _mapper;
    private readonly IAuditTrailRepository _auditTrailRepository;
    private readonly IGitHubWebhookQueue _gitHubQueue;
    private readonly IVerificationService _verificationService;
    private static readonly JsonSerializerOptions PayloadOptions = new(JsonSerializerDefaults.Web);

    public WorkspaceService(
        IWorkspaceRepository workspaceRepository,
        IWorkspaceMemberRepository workspaceMemberRepository,
        IWorkspaceAccessGuard workspaceAccessGuard,
        IProductDefinitionRepository productDefinitionRepository,
        IUserRepository userRepository,
        IGitHubConnectionRepository gitHubConnectionRepository,
        IGitHubOAuthService gitHubOAuthService,
        IGitHubAppService gitHubAppService,
        IEncryptionService encryptionService,
        IEmailSender emailSender,
        IWorkspaceNotifier notifier,
        IAuditTrail auditTrail,
        IFeatureAssignmentRepository assignmentRepository,
        IPlatformSettingsRepository platformSettingsRepository,
        IMapper mapper,
        IAuditTrailRepository auditTrailRepository,
        IGitHubWebhookQueue gitHubQueue,
        IVerificationService verificationService)
    {
        _verificationService = verificationService;
        _auditTrailRepository = auditTrailRepository;
        _gitHubQueue = gitHubQueue;
        _platformSettingsRepository = platformSettingsRepository;
        _notifier = notifier;
        _auditTrail = auditTrail;
        _assignmentRepository = assignmentRepository;
        _workspaceRepository = workspaceRepository;
        _workspaceMemberRepository = workspaceMemberRepository;
        _workspaceAccessGuard = workspaceAccessGuard;
        _productDefinitionRepository = productDefinitionRepository;
        _userRepository = userRepository;
        _gitHubConnectionRepository = gitHubConnectionRepository;
        _gitHubOAuthService = gitHubOAuthService;
        _gitHubAppService = gitHubAppService;
        _encryptionService = encryptionService;
        _emailSender = emailSender;
        _mapper = mapper;
    }

    public async Task<WorkspaceDto> CreateAsync(Guid ownerId, CreateWorkspaceRequest request)
    {
        // An administrator account only runs the platform; the workspaces are the projects of the developers.
        var owner = await _userRepository.GetByIdAsync(ownerId);
        if (owner is { Role: UserRole.Administrator })
        {
            throw new AdminCannotUseWorkspacesException();
        }

        // The workspace keeps its own copy: an administrator changing the settings later never reaches a workspace that exists.
        var settings = await _platformSettingsRepository.GetAsync();

        var workspace = new Workspace
        {
            OwnerId = ownerId,
            Name = request.Name,
            VisionPrompt = request.VisionPrompt,
            LaunchDeadline = request.LaunchDeadline,
            Status = WorkspaceStatus.Active,
            ComplexityBudgetPerDeveloper = settings.ComplexityBudgetPerDeveloper,
            DriftConfidenceThreshold = settings.DefaultDriftThreshold
        };
        await _workspaceRepository.AddAsync(workspace);

        // The creator is automatically the workspace's Manager (matches LOCK's solo-dev rule:
        // a lone active member is always Manager; here they start as the only member either way).
        await _workspaceMemberRepository.AddAsync(new WorkspaceMember
        {
            WorkspaceId = workspace.Id,
            UserId = ownerId,
            Role = WorkspaceMemberRole.Manager,
            Status = WorkspaceMemberStatus.Active
        });

        await _workspaceRepository.SaveChangesAsync();

        return _mapper.Map<WorkspaceDto>(workspace);
    }

    public async Task<List<MyWorkspaceDto>> GetMyWorkspacesAsync(Guid userId)
    {
        var memberships = await _workspaceRepository.GetByMemberUserIdAsync(userId);
        var ids = memberships.Select(m => m.Workspace.Id).ToList();
        // One query after the other: they share the database context.
        var facts = (await _workspaceRepository.GetStageFactsAsync(ids)).ToDictionary(f => f.WorkspaceId);
        var readyForLock = (await _workspaceRepository.GetReadyForLockIdsAsync(ids)).ToHashSet();

        var mine = new List<MyWorkspaceDto>();
        foreach (var (workspace, role) in memberships)
        {
            var dto = _mapper.Map<MyWorkspaceDto>(workspace);
            dto.MyRole = role;

            if (facts.TryGetValue(workspace.Id, out var locked))
            {
                dto.LockedFeatures = locked.NewestOfLocked.Count;
                dto.ApprovedFeatures = locked.NewestOfLocked.Count(s => s == BuildSubmissionStatus.Approved);
                dto.CurrentStage = await StageAfterLockAsync(workspace.Id, locked);
            }
            else
            {
                dto.CurrentStage = readyForLock.Contains(workspace.Id) ? WorkspaceStage.Lock : WorkspaceStage.Define;
            }

            mine.Add(dto);
        }

        return mine;
    }

    private async Task<WorkspaceStage> StageAfterLockAsync(Guid workspaceId, WorkspaceStageFacts facts)
    {
        if (facts.Shipped)
        {
            return WorkspaceStage.Ship;
        }

        if (facts.NewestOfLocked.Count == 0 || facts.NewestOfLocked.Any(s => s != BuildSubmissionStatus.Approved))
        {
            return WorkspaceStage.Build;
        }

        // shortcut: several queries for every fully approved, unshipped workspace; batch them if people hold many of those.
        var verification = await _verificationService.GetReadinessAsync(workspaceId, facts.Version);
        return verification.AllItemsChecked ? WorkspaceStage.Ship : WorkspaceStage.Verify;
    }

    public async Task<WorkspaceDto> GetByIdAsync(Guid userId, Guid workspaceId)
    {
        var workspace = await _workspaceAccessGuard.GetWorkspaceAsMemberAsync(userId, workspaceId);
        return _mapper.Map<WorkspaceDto>(workspace);
    }

    public async Task<WorkspaceDto> UpdateAsync(Guid userId, Guid workspaceId, UpdateWorkspaceRequest request)
    {
        var workspace = await _workspaceAccessGuard.GetWritableWorkspaceAsManagerAsync(userId, workspaceId);

        if (request.Name is not null)
        {
            workspace.Name = request.Name;
        }

        var now = DateTime.UtcNow;

        if (request.VisionPrompt is not null && request.VisionPrompt != workspace.VisionPrompt)
        {
            // The vision prompt is DEFINE's input, so changing it also changes the product definition —
            // and once that is locked, the prompt is frozen with it.
            var productDefinition = await _productDefinitionRepository.GetByWorkspaceIdAsync(workspaceId);
            if (productDefinition is { IsLocked: true })
            {
                throw new ProductDefinitionLockedException();
            }

            workspace.VisionPrompt = request.VisionPrompt;
            productDefinition?.MarkModified(now);
        }

        if (request.LaunchDeadline is not null && request.LaunchDeadline != workspace.LaunchDeadline)
        {
            // After the first Lock the deadline is part of what the team promised: moving it is counted and recorded,
            // and the Ship Card shows both dates.
            if (workspace.FirstLockedAt is not null)
            {
                workspace.DeadlineChangeCount++;
                await _auditTrail.AppendAsync(workspaceId, AuditTypes.DeadlineChanged, userId, new
                {
                    from = workspace.LaunchDeadline,
                    to = request.LaunchDeadline
                });
            }

            workspace.LaunchDeadline = request.LaunchDeadline;
        }

        workspace.UpdatedAt = now;
        _workspaceRepository.Update(workspace);

        await _workspaceRepository.SaveChangesAsync();

        return _mapper.Map<WorkspaceDto>(workspace);
    }

    public async Task ArchiveAsync(Guid userId, Guid workspaceId)
    {
        var workspace = await _workspaceAccessGuard.GetWorkspaceAsManagerAsync(userId, workspaceId);

        workspace.Status = WorkspaceStatus.Archived;
        workspace.UpdatedAt = DateTime.UtcNow;
        _workspaceRepository.Update(workspace);

        await _workspaceRepository.SaveChangesAsync();
    }

    public async Task<List<WorkspaceMemberDto>> GetMembersAsync(Guid userId, Guid workspaceId)
    {
        await _workspaceAccessGuard.GetWorkspaceAsMemberAsync(userId, workspaceId);

        var members = await _workspaceMemberRepository.GetByWorkspaceIdAsync(workspaceId);
        return _mapper.Map<List<WorkspaceMemberDto>>(members);
    }

    public async Task<WorkspaceMemberDto> AddMemberAsync(Guid userId, Guid workspaceId, AddMemberRequest request)
    {
        var workspace = await _workspaceAccessGuard.GetWritableWorkspaceAsManagerAsync(userId, workspaceId);

        var targetUser = await _userRepository.GetByEmailAsync(request.Email)
            ?? throw new NotFoundException($"No user found with email '{request.Email}'.");

        // A locked or removed account can't sign in to take the invitation, and an administrator never joins a workspace.
        // Both answer like an unknown email, so the Manager learns nothing about the account.
        if (targetUser.Status != UserStatus.Active || targetUser.Role == UserRole.Administrator)
        {
            throw new NotFoundException($"No user found with email '{request.Email}'.");
        }

        var existing = await _workspaceMemberRepository.GetByWorkspaceAndUserIdAsync(workspaceId, targetUser.Id);
        if (existing is not null && existing.Status != WorkspaceMemberStatus.Removed)
        {
            throw new WorkspaceMemberAlreadyExistsException();
        }

        // Adding someone doesn't make them a member right away — they must accept first.
        WorkspaceMember member;
        if (existing is not null)
        {
            // Re-invite a previously removed/declined member instead of creating a duplicate row.
            existing.Status = WorkspaceMemberStatus.Invited;
            existing.Role = WorkspaceMemberRole.Developer;
            existing.UpdatedAt = DateTime.UtcNow;
            _workspaceMemberRepository.Update(existing);
            member = existing;
        }
        else
        {
            member = new WorkspaceMember
            {
                WorkspaceId = workspaceId,
                UserId = targetUser.Id,
                Role = WorkspaceMemberRole.Developer,
                Status = WorkspaceMemberStatus.Invited
            };
            await _workspaceMemberRepository.AddAsync(member);
        }

        await _workspaceRepository.SaveChangesAsync();

        await _emailSender.TrySendAsync(
            targetUser.Email,
            $"You've been invited to \"{workspace.Name}\" on ShipMate",
            $"""
             <p>Hi {targetUser.DisplayName},</p>
             <p>You've been invited to join the workspace <strong>{workspace.Name}</strong> on ShipMate.</p>
             <p>Log in and check your pending invitations to accept or decline.</p>
             """);

        member.User = targetUser;
        return _mapper.Map<WorkspaceMemberDto>(member);
    }

    public async Task<WorkspaceMemberDto> UpdateMemberRoleAsync(
        Guid userId, Guid workspaceId, Guid memberUserId, UpdateMemberRoleRequest request)
    {
        await _workspaceAccessGuard.GetWritableWorkspaceAsManagerAsync(userId, workspaceId);

        var targetMembership = await GetActiveMembershipOrThrow(workspaceId, memberUserId);

        // Exactly one Manager per workspace, always — this isn't "add a role", it's "transfer it".
        if (request.Role == WorkspaceMemberRole.Developer && targetMembership.Role == WorkspaceMemberRole.Manager)
        {
            throw new WorkspaceMustHaveManagerException();
        }

        if (request.Role == WorkspaceMemberRole.Manager && targetMembership.Role != WorkspaceMemberRole.Manager)
        {
            var members = await _workspaceMemberRepository.GetByWorkspaceIdAsync(workspaceId);
            var currentManager = members.FirstOrDefault(m => m.Role == WorkspaceMemberRole.Manager);
            if (currentManager is not null)
            {
                currentManager.Role = WorkspaceMemberRole.Developer;
                currentManager.UpdatedAt = DateTime.UtcNow;
                _workspaceMemberRepository.Update(currentManager);
            }
        }

        targetMembership.Role = request.Role;
        targetMembership.UpdatedAt = DateTime.UtcNow;
        _workspaceMemberRepository.Update(targetMembership);

        await _workspaceRepository.SaveChangesAsync();

        return _mapper.Map<WorkspaceMemberDto>(targetMembership);
    }

    public async Task<WorkspaceMemberDto> UpdateMySkillAsync(Guid userId, Guid workspaceId, UpdateMySkillRequest request)
    {
        await _workspaceAccessGuard.GetWritableWorkspaceAsMemberAsync(userId, workspaceId);

        var membership = await GetActiveMembershipOrThrow(workspaceId, userId);
        membership.SkillLevel = request.SkillLevel;
        membership.UpdatedAt = DateTime.UtcNow;
        _workspaceMemberRepository.Update(membership);

        await _workspaceRepository.SaveChangesAsync();
        await NotifyBackupMatchesAsync(workspaceId, userId, request.SkillLevel);

        return _mapper.Map<WorkspaceMemberDto>(membership);
    }

    public async Task RemoveMemberAsync(Guid userId, Guid workspaceId, Guid memberUserId, bool force = false)
    {
        var workspace = await _workspaceAccessGuard.GetWorkspaceAsManagerAsync(userId, workspaceId);

        var targetMembership = await GetActiveMembershipOrThrow(workspaceId, memberUserId);

        // Can't leave a workspace with zero Managers — transfer the role to someone else first.
        if (targetMembership.Role == WorkspaceMemberRole.Manager)
        {
            throw new WorkspaceMustHaveManagerException();
        }

        // Membership is what grants access to the repository, so the access goes first: if GitHub can't take it away,
        // the member stays, and removing again later finishes the job. A forced removal skips this and leaves a record.
        var gitHubUsername = targetMembership.User?.GitHubUsername;
        try
        {
            await RevokeFromRepoAsync(workspace, gitHubUsername);
        }
        catch (GitHubRevokeFailedException) when (force)
        {
            await _auditTrail.AppendAsync(workspaceId, AuditTypes.RepoRevokeSkipped, userId, new { memberUserId, gitHubUsername });
        }

        targetMembership.Status = WorkspaceMemberStatus.Removed;
        targetMembership.UpdatedAt = DateTime.UtcNow;
        _workspaceMemberRepository.Update(targetMembership);

        await ReleaseFeaturesAsync(workspaceId, userId, memberUserId);

        await _workspaceRepository.SaveChangesAsync();

        // After the save, so joining the workspace's messages again is already refused.
        await _notifier.RemoveFromWorkspaceAsync(workspaceId, memberUserId);
    }

    // Everything the removed member held goes back to the team, approved work too: a later push can undo an approval, and
    // only the holder can submit or approve. What was approved is history in the submissions either way.
    private async Task ReleaseFeaturesAsync(Guid workspaceId, Guid managerId, Guid memberUserId)
    {
        var held = (await _assignmentRepository.GetByWorkspaceIdAsync(workspaceId))
            .Where(a => a.AssignedUserId == memberUserId && a.ReleasedAt is null)
            .ToList();
        if (held.Count == 0)
        {
            return;
        }

        var now = DateTime.UtcNow;
        foreach (var assignment in held)
        {
            assignment.ReleasedAt = now;
        }

        await _auditTrail.AppendAsync(workspaceId, AuditTypes.FeatureReleased, managerId,
            new { memberUserId, featureIds = held.Select(a => a.FeatureId).ToList() });
    }

    public async Task<List<WorkspaceInvitationDto>> GetMyInvitationsAsync(Guid userId)
    {
        var invitations = await _workspaceMemberRepository.GetPendingInvitationsByUserIdAsync(userId);
        return _mapper.Map<List<WorkspaceInvitationDto>>(invitations);
    }

    public async Task<WorkspaceMemberDto> AcceptInvitationAsync(Guid userId, Guid workspaceId, AcceptInvitationRequest request)
    {
        var invitation = await GetPendingInvitationOrThrow(userId, workspaceId);

        // An archived workspace can only be read: nobody new joins it or gets its repository. Declining still works.
        var workspace = await _workspaceRepository.GetByIdAsync(workspaceId);
        if (workspace?.Status == WorkspaceStatus.Archived)
        {
            throw new WorkspaceArchivedException();
        }

        // Members get access to the repository, which goes by their GitHub name: nobody joins without one.
        var gitHubUsername = invitation.User?.GitHubUsername;
        if (string.IsNullOrWhiteSpace(gitHubUsername))
        {
            throw new GitHubRequiredToJoinException();
        }

        invitation.Status = WorkspaceMemberStatus.Active;
        invitation.SkillLevel = request.SkillLevel;
        invitation.UpdatedAt = DateTime.UtcNow;
        _workspaceMemberRepository.Update(invitation);

        await _workspaceRepository.SaveChangesAsync();
        await NotifyBackupMatchesAsync(workspaceId, userId, request.SkillLevel);
        var repoInvite = await InviteToRepoAsync(workspace, gitHubUsername);

        var dto = _mapper.Map<WorkspaceMemberDto>(invitation);
        dto.RepoInvite = repoInvite;
        return dto;
    }

    // Joining or linking must not fail because GitHub does: a refused or failed invitation is left on record,
    // and the access is granted by hand.
    private async Task<string> InviteToRepoAsync(Workspace? workspace, string gitHubUsername)
    {
        if (workspace is not { GitHubInstallationId: { } installationId, GitHubRepoOwner: { } owner, GitHubRepoName: { } repo })
        {
            return RepoInviteNoRepo;
        }

        try
        {
            var sent = await _gitHubAppService.InviteCollaboratorAsync(installationId, owner, repo, gitHubUsername);
            return sent ? RepoInviteSent : RepoInviteAlreadyHasAccess;
        }
        catch (AppException ex) when (ex is GitHubRequestFailedException or GitHubAppUninstalledException)
        {
            // One record per save: each one is chained to the last record already stored.
            await _auditTrail.AppendAsync(workspace.Id, AuditTypes.RepoInviteFailed, null, new { gitHubUsername, reason = ex.ErrorCode });
            await _workspaceRepository.SaveChangesAsync();
            return RepoInviteFailed;
        }
    }

    // The repository was linked after these people joined: they get in now. The Manager linked it, so already has access.
    private async Task InviteMembersToRepoAsync(Workspace workspace)
    {
        var members = await _workspaceMemberRepository.GetByWorkspaceIdAsync(workspace.Id);
        foreach (var member in members.Where(m =>
                     m.Status == WorkspaceMemberStatus.Active && m.Role != WorkspaceMemberRole.Manager))
        {
            if (!string.IsNullOrWhiteSpace(member.User?.GitHubUsername))
            {
                await InviteToRepoAsync(workspace, member.User.GitHubUsername);
            }
        }
    }

    // Takes a member's access to the repository away. Not finishing is an error, not something to swallow: a member who is
    // gone from the workspace but still holds access is exactly what this is meant to prevent.
    private async Task RevokeFromRepoAsync(Workspace workspace, string? gitHubUsername)
    {
        if (string.IsNullOrWhiteSpace(gitHubUsername)
            || workspace is not { GitHubInstallationId: { } installationId, GitHubRepoOwner: { } owner, GitHubRepoName: { } repo })
        {
            return;
        }

        try
        {
            await _gitHubAppService.RemoveCollaboratorAsync(installationId, owner, repo, gitHubUsername);
        }
        catch (GitHubRequestFailedException)
        {
            throw new GitHubRevokeFailedException();
        }
    }

    // The repository is being left: its feature-branch ruleset and the required ShipMate check on the default branch go,
    // or the owner is left with a check nobody reports and a main that can't be merged into. A failure doesn't hold the
    // unlink up (there is nothing to retry once the link is gone); it is recorded so the owner knows to clean up by hand.
    private async Task RemoveRepoLockAsync(Workspace workspace)
    {
        if (workspace is not { GitHubInstallationId: { } installationId, GitHubRepoOwner: { } owner, GitHubRepoName: { } repo })
        {
            return;
        }

        try
        {
            await _gitHubAppService.RemoveRepoLockAsync(installationId, owner, repo);
        }
        catch (AppException ex) when (ex is GitHubRequestFailedException or GitHubAppUninstalledException)
        {
            await _auditTrail.AppendAsync(workspace.Id, AuditTypes.RepoCleanupFailed, null, new { owner, repo, reason = ex.ErrorCode });
        }
    }

    // The repository is being unlinked or swapped: every member loses it. The Manager keeps theirs, as it was never granted here.
    private async Task RevokeMembersFromRepoAsync(Workspace workspace)
    {
        var members = await _workspaceMemberRepository.GetByWorkspaceIdAsync(workspace.Id);
        foreach (var member in members.Where(m =>
                     m.Status == WorkspaceMemberStatus.Active && m.Role != WorkspaceMemberRole.Manager))
        {
            await RevokeFromRepoAsync(workspace, member.User?.GitHubUsername);
        }
    }

    // A backup feature is waiting for someone skilled enough: tell the person whose skill just reached it.
    // Nothing needs scanning in the background, since the open backup features are right there in the latest snapshot.
    private async Task NotifyBackupMatchesAsync(Guid workspaceId, Guid userId, int skillLevel)
    {
        var snapshot = await _productDefinitionRepository.GetLatestSnapshotAsync(workspaceId);
        var matches = snapshot?.Features
            .Where(f => f.Status == SnapshotFeatureStatus.Backup && FeatureAssignmentPolicy.IsQualified(skillLevel, f.Complexity))
            .Select(f => new { featureId = f.FeatureId, featureName = f.Name })
            .ToList();
        if (matches is not { Count: > 0 })
        {
            return;
        }

        await _notifier.PublishToUsersAsync([userId], WorkspaceEvents.BackupFeatureMatched, new { workspaceId, features = matches });
    }

    public async Task DeclineInvitationAsync(Guid userId, Guid workspaceId)
    {
        var invitation = await GetPendingInvitationOrThrow(userId, workspaceId);

        invitation.Status = WorkspaceMemberStatus.Removed;
        invitation.UpdatedAt = DateTime.UtcNow;
        _workspaceMemberRepository.Update(invitation);

        await _workspaceRepository.SaveChangesAsync();
    }

    // Taking access back is still allowed on an archived workspace, like removing a member.
    public async Task CancelInvitationAsync(Guid userId, Guid workspaceId, Guid memberId)
    {
        await _workspaceAccessGuard.GetWorkspaceAsManagerAsync(userId, workspaceId);

        var invitation = await _workspaceMemberRepository.GetByIdAsync(workspaceId, memberId)
            ?? throw new NotFoundException("Invitation", memberId);
        if (invitation.Status != WorkspaceMemberStatus.Invited)
        {
            throw new InvitationNotPendingException();
        }

        // As when the invitee declines: the row stays, so the same person can be invited again.
        invitation.Status = WorkspaceMemberStatus.Removed;
        invitation.UpdatedAt = DateTime.UtcNow;
        _workspaceMemberRepository.Update(invitation);

        await _workspaceRepository.SaveChangesAsync();
    }

    private async Task<WorkspaceMember> GetPendingInvitationOrThrow(Guid userId, Guid workspaceId)
    {
        var invitation = await _workspaceMemberRepository.GetByWorkspaceAndUserIdAsync(workspaceId, userId);
        if (invitation is null || invitation.Status != WorkspaceMemberStatus.Invited)
        {
            throw new NotFoundException($"No pending invitation for workspace '{workspaceId}'.");
        }

        return invitation;
    }

    public async Task<List<GitHubRepoDto>> GetAvailableGitHubReposAsync(Guid userId, Guid workspaceId)
    {
        await _workspaceAccessGuard.GetWorkspaceAsManagerAsync(userId, workspaceId);

        var accessToken = await GetValidGitHubAccessTokenOrThrow(userId);

        return await _gitHubOAuthService.GetUserRepositoriesAsync(accessToken);
    }

    public async Task<WorkspaceDto> LinkGitHubRepoAsync(Guid userId, Guid workspaceId, LinkGitHubRepoRequest request)
    {
        var workspace = await _workspaceAccessGuard.GetWritableWorkspaceAsManagerAsync(userId, workspaceId);

        var accessToken = await GetValidGitHubAccessTokenOrThrow(userId);

        // Don't trust the owner/name strings blindly — confirm the Manager actually has access
        // to this exact repo before linking it (avoid linking a repo they don't own/can't reach).
        var accessibleRepos = await _gitHubOAuthService.GetUserRepositoriesAsync(accessToken);
        var linked = accessibleRepos.FirstOrDefault(r =>
            string.Equals(r.Owner, request.Owner, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.Name, request.Name, StringComparison.OrdinalIgnoreCase))
            ?? throw new GitHubRepoNotAccessibleException();

        // The Bot invites every member and sets rules on this repo, so a read-only user must not be able to point it here.
        if (!linked.IsAdmin)
        {
            throw new GitHubRepoNotAdminException();
        }

        // The Bot does all the writing on the repo, so the App must be installed there first.
        var installation = await _gitHubAppService.FindInstallationAsync(request.Owner, request.Name)
            ?? throw new GitHubAppNotInstalledException(_gitHubAppService.InstallUrl);

        // Nothing to protect yet: say so now rather than leave the merge gate off with no way to switch it on later.
        if (!await _gitHubAppService.RepoHasCommitsAsync(installation.Id, request.Owner, request.Name))
        {
            throw new GitHubRepoEmptyException();
        }

        // Code reaches the default branch only through a pull request the Bot has put its check on. This comes before anything
        // is taken off the old repository: if the new one refuses, the old one must still be locked.
        var mergeGateEnabled = await _gitHubAppService.EnsureMergeGateAsync(
            installation.Id, installation.IsOrganization, request.Owner, request.Name);

        // Where the workspace was before: the repository linked now, or else the last one it was unlinked from.
        var left = (await _auditTrailRepository.GetByTypeAsync(workspaceId, AuditTypes.RepoUnlinked))
            .Select(e => JsonSerializer.Deserialize<LeftRepo>(e.Payload, PayloadOptions)!)
            .ToList();
        var isLinked = workspace.GitHubInstallationId is not null;
        var previous = isLinked
            ? new LeftRepo(workspace.GitHubRepoOwner!, workspace.GitHubRepoName!, null)
            : left.LastOrDefault();
        var movesToOtherRepo = previous is not null && !previous.Is(request.Owner, request.Name);

        // Moving to another repository: nobody keeps access to the old one. Nothing is changed if that can't be done.
        if (isLinked && movesToOtherRepo)
        {
            await RevokeMembersFromRepoAsync(workspace);
            await RecordRepoLeftAsync(workspace, userId);
            await RemoveRepoLockAsync(workspace);
        }

        // The bookmark is a commit of one repository. Coming back to one carries on from where it was left, so what was
        // pushed meanwhile is still looked at; a new one marks its own starting point at the first check.
        if (!isLinked || movesToOtherRepo)
        {
            workspace.LastAuditedMainSha = left.LastOrDefault(r => r.Is(request.Owner, request.Name))?.LastAuditedMainSha;
        }

        workspace.GitHubRepoOwner = request.Owner;
        workspace.GitHubRepoName = request.Name;
        workspace.GitHubInstallationId = installation.Id;
        workspace.GitHubRepoIsOrganization = installation.IsOrganization;
        workspace.GitHubMergeGateEnabled = mergeGateEnabled;

        workspace.UpdatedAt = DateTime.UtcNow;
        _workspaceRepository.Update(workspace);

        await _workspaceRepository.SaveChangesAsync();

        // Members who joined before the repository existed (or before it moved) get in now.
        await InviteMembersToRepoAsync(workspace);

        // Unlinking took the lock off the branches already handed out; they are locked again, in the new repository if it moved.
        await LockHeldBranchesAsync(workspace, movesToOtherRepo);

        // Not left to the next push: with everything approved, the workspace could ship before main is looked at.
        _gitHubQueue.Enqueue(new MainCheck(workspaceId, MainCheckTrigger.Submit));

        return _mapper.Map<WorkspaceDto>(workspace);
    }

    // A branch that can't be locked now is marked as not created, so its holder retries it through the usual retry.
    private async Task LockHeldBranchesAsync(Workspace workspace, bool repoChanged)
    {
        var assignments = await _assignmentRepository.GetByWorkspaceIdAsync(workspace.Id);
        if (assignments.Count == 0)
        {
            return;
        }

        // Commits approved in the old repository say nothing about a branch in a new one.
        if (repoChanged)
        {
            foreach (var assignment in assignments)
            {
                assignment.LastApprovedSha = null;
            }
        }

        var held = assignments.Where(a => a.ReleasedAt is null && a.BranchCreatedAt is not null).ToList();
        foreach (var assignment in held)
        {
            try
            {
                await _gitHubAppService.CreateProtectedBranchAsync(
                    workspace.GitHubInstallationId!.Value, workspace.GitHubRepoIsOrganization,
                    workspace.GitHubRepoOwner!, workspace.GitHubRepoName!, assignment.BranchName);
            }
            catch (AppException)
            {
                assignment.BranchCreatedAt = null;
            }
        }

        await _assignmentRepository.SaveChangesAsync();
    }

    public async Task UnlinkGitHubRepoAsync(Guid userId, Guid workspaceId)
    {
        var workspace = await _workspaceAccessGuard.GetWorkspaceAsManagerAsync(userId, workspaceId);

        // Members lose the repository, and ShipMate's rules come off it, before the link is forgotten: the link is what
        // says where the repository is.
        await RevokeMembersFromRepoAsync(workspace);
        // Before the lock comes off: from here on nothing keeps the main branch as it is.
        await RecordRepoLeftAsync(workspace, userId);
        await RemoveRepoLockAsync(workspace);

        workspace.GitHubRepoOwner = null;
        workspace.GitHubRepoName = null;
        workspace.GitHubInstallationId = null;
        workspace.GitHubRepoIsOrganization = false;
        workspace.GitHubMergeGateEnabled = false;
        workspace.LastAuditedMainSha = null;
        workspace.UpdatedAt = DateTime.UtcNow;
        _workspaceRepository.Update(workspace);

        await _workspaceRepository.SaveChangesAsync();
    }

    private sealed record LeftRepo(string Owner, string Repo, string? LastAuditedMainSha)
    {
        public bool Is(string owner, string repo) =>
            string.Equals(Owner, owner, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Repo, repo, StringComparison.OrdinalIgnoreCase);
    }

    // What was checked on the repository being left, so that coming back to it carries on from there.
    private async Task RecordRepoLeftAsync(Workspace workspace, Guid managerId)
    {
        if (workspace is not { GitHubInstallationId: { } installationId, GitHubRepoOwner: { } owner, GitHubRepoName: { } repo })
        {
            return;
        }

        var bookmark = workspace.LastAuditedMainSha;
        // Locked and never checked: what is on the main branch now is where the watching stopped.
        if (bookmark is null && workspace.FirstLockedAt is not null)
        {
            try
            {
                var branch = await _gitHubAppService.GetDefaultBranchAsync(installationId, owner, repo);
                bookmark = await _gitHubAppService.GetBranchHeadShaAsync(installationId, owner, repo, branch);
            }
            catch (AppException)
            {
                // A repository GitHub no longer answers for can still be unlinked.
            }
        }

        await _auditTrail.AppendAsync(workspace.Id, AuditTypes.RepoUnlinked, managerId,
            new LeftRepo(owner, repo, bookmark));
    }

    private Task<string> GetValidGitHubAccessTokenOrThrow(Guid userId) =>
        GitHubAccessTokens.GetValidOrThrowAsync(_gitHubConnectionRepository, _gitHubOAuthService, _encryptionService,
            _workspaceRepository.SaveChangesAsync, userId);

    private async Task<WorkspaceMember> GetActiveMembershipOrThrow(Guid workspaceId, Guid memberUserId)
    {
        var membership = await _workspaceMemberRepository.GetByWorkspaceAndUserIdAsync(workspaceId, memberUserId);
        if (membership is null || membership.Status != WorkspaceMemberStatus.Active)
        {
            throw new NotFoundException("WorkspaceMember", memberUserId);
        }

        return membership;
    }
}
