using AutoMapper;
using ShipMate.Application.Ai;
using ShipMate.Application.Ai.Define;
using ShipMate.Application.Ai.Lock;
using ShipMate.Application.DTOs.ProductDefinitions;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Domain.Common;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Domain.Policies;

namespace ShipMate.Application.Services;

public class FeatureChallengeService : IFeatureChallengeService
{
    private readonly IFeatureChallengeRepository _challengeRepository;
    private readonly IProductDefinitionRepository _productDefinitionRepository;
    private readonly IFeatureAssignmentRepository _assignmentRepository;
    private readonly IWorkspaceMemberRepository _workspaceMemberRepository;
    private readonly IWorkspaceAccessGuard _workspaceAccessGuard;
    private readonly IAiGateway _aiGateway;
    private readonly IAuditTrail _auditTrail;
    private readonly IWorkspaceNotifier _notifier;
    private readonly IGitHubAppService _gitHubAppService;
    private readonly IVerificationChecklistRepository _verificationChecklistRepository;
    private readonly IVerificationCategorizationQueue _categorizationQueue;
    private readonly IShipCardRepository _shipCardRepository;
    private readonly IMapper _mapper;

    public FeatureChallengeService(
        IFeatureChallengeRepository challengeRepository,
        IProductDefinitionRepository productDefinitionRepository,
        IFeatureAssignmentRepository assignmentRepository,
        IWorkspaceMemberRepository workspaceMemberRepository,
        IWorkspaceAccessGuard workspaceAccessGuard,
        IAiGateway aiGateway,
        IAuditTrail auditTrail,
        IWorkspaceNotifier notifier,
        IGitHubAppService gitHubAppService,
        IVerificationChecklistRepository verificationChecklistRepository,
        IVerificationCategorizationQueue categorizationQueue,
        IShipCardRepository shipCardRepository,
        IMapper mapper)
    {
        _shipCardRepository = shipCardRepository;
        _gitHubAppService = gitHubAppService;
        _verificationChecklistRepository = verificationChecklistRepository;
        _categorizationQueue = categorizationQueue;
        _challengeRepository = challengeRepository;
        _productDefinitionRepository = productDefinitionRepository;
        _assignmentRepository = assignmentRepository;
        _workspaceMemberRepository = workspaceMemberRepository;
        _workspaceAccessGuard = workspaceAccessGuard;
        _aiGateway = aiGateway;
        _auditTrail = auditTrail;
        _notifier = notifier;
        _mapper = mapper;
    }

    public async Task<FeatureChallengeDto> SubmitAsync(
        Guid userId, Guid workspaceId, SubmitChallengeRequest request, CancellationToken cancellationToken = default)
    {
        var workspace = await _workspaceAccessGuard.GetWritableWorkspaceAsMemberAsync(userId, workspaceId);

        var snapshot = await GetSnapshotOrThrow(workspaceId);
        var productDefinition = await _productDefinitionRepository.GetByWorkspaceIdAsync(workspaceId);

        var challenge = new FeatureChallenge
        {
            WorkspaceId = workspaceId,
            RequestedByUserId = userId,
            Name = request.Name.Trim(),
            Description = request.Description.Trim(),
            Reason = request.Reason.Trim(),
            Scope = string.IsNullOrWhiteSpace(request.Scope) ? null : request.Scope.Trim(),
            AcceptanceCriteria = Feature.NormalizeAcceptanceCriteria(request.AcceptanceCriteria),
            Layer = request.Layer
        };

        var scoring = await ComplexityScoringClient.ScoreAsync(_aiGateway, new ComplexityScoringInput
        {
            Problem = productDefinition?.Problem,
            Solution = productDefinition?.Solution,
            Features =
            [
                new ComplexityScoringFeatureInput
                {
                    Id = challenge.FeatureId.ToString(),
                    Name = challenge.Name,
                    Description = challenge.Description,
                    Scope = challenge.Scope,
                    Layer = challenge.Layer is null ? null : AiJson.NamingPolicy.ConvertName(challenge.Layer.Value.ToString())
                }
            ]
        }, cancellationToken);
        challenge.ProposedComplexity = scoring.Scores[0].Complexity;

        await _challengeRepository.AddAsync(challenge);
        await _challengeRepository.SaveChangesAsync();
        await NotifyChangedAsync(challenge);

        return await ToDtoAsync(challenge, snapshot, workspace.ComplexityBudgetPerDeveloper);
    }

    public async Task<ChallengeDraftDto> DraftAsync(
        Guid userId, Guid workspaceId, DraftChallengeRequest request, CancellationToken cancellationToken = default)
    {
        await _workspaceAccessGuard.GetWritableWorkspaceAsMemberAsync(userId, workspaceId);

        var snapshot = await GetSnapshotOrThrow(workspaceId);
        var productDefinition = await _productDefinitionRepository.GetByWorkspaceIdAsync(workspaceId);
        var answered = (request.AnsweredQuestions ?? [])
            .Select((a, index) => new DefineAnsweredQuestionInput
            {
                Id = $"a{index + 1}", Question = a.Question.Trim(), Answer = a.Answer.Trim()
            })
            .ToList();

        var draft = await ChallengeDraftClient.DraftAsync(_aiGateway, new ChallengeDraftInput
        {
            Name = request.Name.Trim(),
            Description = request.Description.Trim(),
            Problem = productDefinition?.Problem,
            Solution = productDefinition?.Solution,
            PrimaryPersona = productDefinition?.LockedPersona?.PrimaryPersona,
            Constraints = productDefinition?.Constraints,
            Features = snapshot.Features
                .Where(f => f.Status != SnapshotFeatureStatus.Replaced)
                .Select(f => new PersonaConflictFeatureInput { Name = f.Name, Description = f.Description, Scope = f.Scope })
                .ToList(),
            AnsweredQuestions = answered.Count == 0 ? null : answered
        }, cancellationToken);

        return new ChallengeDraftDto(
            draft.ClarifyingQuestions.Select(ClarifyingQuestionDto.From).ToList(),
            draft.Description, draft.Scope, draft.AcceptanceCriteria);
    }

    public async Task<FeatureChallengeDto> ConfirmComplexityAsync(
        Guid userId, Guid workspaceId, Guid challengeId, ConfirmChallengeComplexityRequest request)
    {
        var workspace = await _workspaceAccessGuard.GetWritableWorkspaceAsMemberAsync(userId, workspaceId);

        var challenge = await GetChallengeOrThrow(workspaceId, challengeId);
        if (challenge.Status != ChallengeStatus.Open)
        {
            throw new ChallengeAlreadyDecidedException();
        }

        var membership = await _workspaceMemberRepository.GetByWorkspaceAndUserIdAsync(workspaceId, userId);
        if (challenge.RequestedByUserId != userId && membership?.Role != WorkspaceMemberRole.Manager)
        {
            throw new WorkspacePermissionDeniedException();
        }

        challenge.Complexity = request.Complexity;
        await _challengeRepository.SaveChangesAsync();
        await NotifyChangedAsync(challenge);

        return await ToDtoAsync(challenge, await GetSnapshotOrThrow(workspaceId), workspace.ComplexityBudgetPerDeveloper);
    }

    public async Task<List<FeatureChallengeDto>> GetAllAsync(Guid userId, Guid workspaceId)
    {
        var workspace = await _workspaceAccessGuard.GetWorkspaceAsMemberAsync(userId, workspaceId);

        var snapshot = await GetSnapshotOrThrow(workspaceId);
        var challenges = await _challengeRepository.GetByWorkspaceIdAsync(workspaceId);

        var shipped = await GetShippedFeatureIdsAsync(workspaceId);
        var result = new List<FeatureChallengeDto>();
        foreach (var challenge in challenges)
        {
            result.Add(await ToDtoAsync(challenge, snapshot, workspace.ComplexityBudgetPerDeveloper, shipped));
        }

        return result;
    }

    public async Task<FeatureChallengeDto> GetAsync(Guid userId, Guid workspaceId, Guid challengeId)
    {
        var workspace = await _workspaceAccessGuard.GetWorkspaceAsMemberAsync(userId, workspaceId);

        var challenge = await GetChallengeOrThrow(workspaceId, challengeId);
        return await ToDtoAsync(challenge, await GetSnapshotOrThrow(workspaceId), workspace.ComplexityBudgetPerDeveloper);
    }

    public async Task<FeatureChallengeDto> ApproveAsync(
        Guid userId, Guid workspaceId, Guid challengeId, ApproveChallengeRequest request)
    {
        var workspace = await _workspaceAccessGuard.GetWritableWorkspaceAsManagerAsync(userId, workspaceId);

        var challenge = await GetChallengeOrThrow(workspaceId, challengeId);
        if (challenge.Status != ChallengeStatus.Open)
        {
            throw new ChallengeAlreadyDecidedException();
        }

        if (challenge.Complexity is null)
        {
            throw new ChallengeComplexityNotConfirmedException();
        }

        var snapshot = await GetSnapshotOrThrow(workspaceId);
        var skills = await GetActiveMemberSkillsAsync(workspaceId);
        var next = MvpSnapshotEvolution.NextVersion(snapshot, userId, skills.Count);
        var assignments = await GetActiveAssignmentsAsync(workspaceId);

        var removedCommitted = false;
        switch (request.Action)
        {
            case ChallengeAction.AddDirectly:
                MvpSnapshotEvolution.AddFeature(next, challenge, SnapshotFeatureStatus.Locked);
                break;

            case ChallengeAction.Backup:
                if (challenge.Complexity <= skills.Where(s => s is not null).Select(s => s!.Value).DefaultIfEmpty(0).Max())
                {
                    throw new BackupNotApplicableException();
                }

                MvpSnapshotEvolution.AddFeature(next, challenge, SnapshotFeatureStatus.Backup);
                break;

            case ChallengeAction.RemoveAndReplace:
                removedCommitted = ApplyRemoveAndReplace(snapshot, next, challenge, request, assignments);
                break;
        }

        var gate = LockGatePolicy.Evaluate(MvpSnapshotEvolution.ActiveFeatures(next, await GetShippedFeatureIdsAsync(workspaceId)), skills, workspace.ComplexityBudgetPerDeveloper);
        if (!gate.IsPassed)
        {
            throw new LockGateFailedException(LockGateDto.From(gate));
        }

        next.Hash = MvpSnapshotHasher.Compute(next);
        await _productDefinitionRepository.AddSnapshotAsync(next);

        // Every new version is checked again from scratch; only where the Manager listed a feature is kept.
        var previousList = await _verificationChecklistRepository.GetCurrentByVersionAsync(workspaceId, snapshot.Version);
        await _verificationChecklistRepository.AddAsync(VerificationChecklist.CreateFor(next, previousList));

        // Written in the same save as the new snapshot, so a scope change can't happen without its record.
        await _auditTrail.AppendAsync(workspaceId, AuditTypes.ScopeChange, userId, new
        {
            challengeId = challenge.Id,
            action = request.Action.ToString(),
            featureId = challenge.FeatureId,
            reason = challenge.Reason,
            removedFeatureId = request.Action == ChallengeAction.RemoveAndReplace ? request.RemoveFeatureId : null,
            replacementFeatureId = request.Action == ChallengeAction.RemoveAndReplace ? request.ReplacementFeatureId : null,
            fromVersion = snapshot.Version,
            toVersion = next.Version,
            hash = next.Hash
        });

        var now = DateTime.UtcNow;
        var released = ReleaseReplacedAssignments(snapshot, next, assignments, now);

        challenge.Status = ChallengeStatus.Approved;
        challenge.DecidedByUserId = userId;
        challenge.DecidedAt = now;
        challenge.Action = request.Action;
        challenge.ResultingSnapshotVersion = next.Version;
        if (request.Action == ChallengeAction.RemoveAndReplace)
        {
            challenge.RemovedFeatureId = request.RemoveFeatureId;
            challenge.DependentsResolution = request.DependentsResolution;
            challenge.ReplacementFeatureId = request.ReplacementFeatureId;
            challenge.CommittedRemovalConfirmed = removedCommitted && request.ConfirmCommittedRemoval;
        }

        await _challengeRepository.SaveChangesAsync();

        // Only once the new list is saved: the AI sorts what the Manager didn't, in the background.
        _categorizationQueue.Enqueue(workspaceId, next.Version);
        await NotifyChangedAsync(challenge);

        await DeleteReleasedBranchesAsync(workspace, released);

        if (request.Action == ChallengeAction.RemoveAndReplace)
        {
            await NotifyRemovalAsync(workspaceId, snapshot, request.RemoveFeatureId!.Value, assignments);
        }

        return await ToDtoAsync(challenge, next, workspace.ComplexityBudgetPerDeveloper);
    }

    // Returns whether the removed feature came from the committed list.
    private static bool ApplyRemoveAndReplace(
        MvpSnapshot snapshot, MvpSnapshot next, FeatureChallenge challenge, ApproveChallengeRequest request,
        IReadOnlyList<FeatureAssignment> assignments)
    {
        var removedId = request.RemoveFeatureId!.Value;
        var removed = snapshot.Features.FirstOrDefault(f => f.FeatureId == removedId && f.Status != SnapshotFeatureStatus.Replaced)
            ?? throw new NotFoundException("Feature", removedId);

        var removedCommitted = removed.Origin == FeatureOrigin.FromCommittedList;
        if (removedCommitted && !request.ConfirmCommittedRemoval)
        {
            throw new CommittedRemovalNotConfirmedException();
        }

        var error = MvpSnapshotEvolution.RemoveAndReplace(
            next, challenge, removedId, request.DependentsResolution, request.ReplacementFeatureId);

        switch (error)
        {
            case EvolutionError.DependentsResolutionRequired:
                throw new DependentsResolutionRequiredException(
                    Affected(snapshot, MvpSnapshotEvolution.DependentsOf(snapshot, removedId), assignments));
            case EvolutionError.ReplacementInvalid:
                throw new InvalidReplacementException();
            case EvolutionError.RemovedFeatureNotFound:
                throw new NotFoundException("Feature", removedId);
        }

        return removedCommitted;
    }

    public async Task<ReplacementCheckDto> CheckReplacementAsync(
        Guid userId, Guid workspaceId, Guid challengeId, ReplacementCheckRequest request,
        CancellationToken cancellationToken = default)
    {
        await _workspaceAccessGuard.GetWritableWorkspaceAsManagerAsync(userId, workspaceId);

        var challenge = await GetChallengeOrThrow(workspaceId, challengeId);
        if (challenge.Status != ChallengeStatus.Open)
        {
            throw new ChallengeAlreadyDecidedException();
        }

        var snapshot = await GetSnapshotOrThrow(workspaceId);
        var replacement = snapshot.Features.FirstOrDefault(f =>
                f.FeatureId == request.ReplacementFeatureId && f.Status != SnapshotFeatureStatus.Replaced)
            ?? throw new InvalidReplacementException();

        var persona = (await _productDefinitionRepository.GetByWorkspaceIdAsync(workspaceId))?.LockedPersona
            ?? throw new ProductDefinitionNotAnalyzedException();

        var result = await PersonaConflictClient.CheckAsync(_aiGateway, new PersonaConflictInput
        {
            Persona = new DefinePersona
            {
                PrimaryPersona = persona.PrimaryPersona,
                Reason = persona.Reason,
                SupportingRoles = persona.SupportingRoles
                    .Select(r => new DefineSupportingRole { Name = r.Name, Reason = r.Reason })
                    .ToList()
            },
            Feature = new PersonaConflictFeatureInput
            {
                Name = replacement.Name,
                Description = replacement.Description,
                Scope = replacement.Scope
            }
        }, cancellationToken);

        challenge.PersonaCheckFeatureId = replacement.FeatureId;
        challenge.PersonaConflict = result.PersonaConflict;
        challenge.PersonaConflictReason = result.Reason;
        await _challengeRepository.SaveChangesAsync();

        return new ReplacementCheckDto(replacement.FeatureId, result.PersonaConflict, result.Reason);
    }

    public async Task<FeatureChallengeDto> RejectAsync(
        Guid userId, Guid workspaceId, Guid challengeId, RejectChallengeRequest request)
    {
        var workspace = await _workspaceAccessGuard.GetWritableWorkspaceAsManagerAsync(userId, workspaceId);

        var challenge = await GetChallengeOrThrow(workspaceId, challengeId);
        if (challenge.Status != ChallengeStatus.Open)
        {
            throw new ChallengeAlreadyDecidedException();
        }

        // A rejected challenge changes nothing in the snapshot; the row itself is the record.
        challenge.Status = ChallengeStatus.Rejected;
        challenge.DecidedByUserId = userId;
        challenge.DecidedAt = DateTime.UtcNow;
        challenge.RejectionReason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        await _challengeRepository.SaveChangesAsync();
        await NotifyChangedAsync(challenge);

        return await ToDtoAsync(challenge, await GetSnapshotOrThrow(workspaceId), workspace.ComplexityBudgetPerDeveloper);
    }

    private async Task<FeatureChallengeDto> ToDtoAsync(
        FeatureChallenge challenge, MvpSnapshot snapshot, int budgetPerDeveloper, HashSet<Guid>? shipped = null)
    {
        var dto = _mapper.Map<FeatureChallengeDto>(challenge);

        if (challenge.Status == ChallengeStatus.Open && challenge.Complexity is not null)
        {
            var skills = await GetActiveMemberSkillsAsync(challenge.WorkspaceId);
            var assignments = await GetActiveAssignmentsAsync(challenge.WorkspaceId);
            var recommendation = ChallengeRecommendationPolicy.Recommend(
                MvpSnapshotEvolution.ActiveFeatures(snapshot, shipped ?? await GetShippedFeatureIdsAsync(challenge.WorkspaceId)),
                challenge.Complexity.Value, skills, budgetPerDeveloper);

            dto.Recommendation = new ChallengeRecommendationDto
            {
                Action = recommendation.Action,
                FeatureToRemove = recommendation.FeatureToRemove is { } candidate
                    ? new RemovalCandidateDto(candidate.Id, candidate.Name, candidate.Complexity!.Value,
                        candidate.IsCommitted, AssigneeOf(candidate.Id, assignments))
                    : null,
                AffectedDependents = recommendation.FeatureToRemove is { } removal
                    ? Affected(snapshot, MvpSnapshotEvolution.DependentsOf(snapshot, removal.Id), assignments)
                    : new List<AffectedFeatureDto>()
            };
        }

        return dto;
    }

    // Whoever held the removed feature, or one that depended on it, is told: their work just changed under them.
    private async Task NotifyRemovalAsync(
        Guid workspaceId, MvpSnapshot snapshot, Guid removedFeatureId, IReadOnlyList<FeatureAssignment> assignments)
    {
        var affected = MvpSnapshotEvolution.DependentsOf(snapshot, removedFeatureId).Append(removedFeatureId).ToHashSet();
        var holders = assignments.Where(a => affected.Contains(a.FeatureId)).Select(a => a.AssignedUserId);

        await _notifier.PublishToUsersAsync(holders, WorkspaceEvents.FeatureRemoved, new
        {
            workspaceId,
            featureId = removedFeatureId,
            featureName = snapshot.Features.First(f => f.FeatureId == removedFeatureId).Name,
            dependentFeatureIds = affected.Where(id => id != removedFeatureId).ToList()
        });
    }

    // A replaced feature is out of the scope, so its branch has no reason to stay locked on the repository. It is done
    // after the approval is saved and never undoes it: a branch that couldn't be deleted is left on record.
    private async Task DeleteReleasedBranchesAsync(Workspace workspace, IEnumerable<FeatureAssignment> released)
    {
        if (workspace is not { GitHubInstallationId: { } installationId, GitHubRepoOwner: { } owner, GitHubRepoName: { } repo })
        {
            return;
        }

        var failed = new List<string>();
        foreach (var assignment in released.Where(a => a.BranchCreatedAt is not null))
        {
            try
            {
                await _gitHubAppService.DeleteBranchAsync(installationId, owner, repo, assignment.BranchName);
            }
            catch (AppException ex) when (ex is GitHubRequestFailedException or GitHubAppUninstalledException)
            {
                failed.Add(assignment.BranchName);
            }
        }

        if (failed.Count > 0)
        {
            await _auditTrail.AppendAsync(workspace.Id, AuditTypes.RepoBranchCleanupFailed, null, new { branches = failed });
            await _challengeRepository.SaveChangesAsync();
        }
    }

    private Task NotifyChangedAsync(FeatureChallenge challenge) =>
        _notifier.PublishAsync(challenge.WorkspaceId, WorkspaceEvents.FeatureChallengeChanged,
            new { challengeId = challenge.Id, status = challenge.Status.ToString() });

    // A feature replaced by this approval is no longer held by anyone; its assignment stays as history.
    private static List<FeatureAssignment> ReleaseReplacedAssignments(
        MvpSnapshot previous, MvpSnapshot next, IEnumerable<FeatureAssignment> assignments, DateTime now)
    {
        var alreadyReplaced = previous.Features
            .Where(f => f.Status == SnapshotFeatureStatus.Replaced)
            .Select(f => f.FeatureId)
            .ToHashSet();
        var replacedNow = next.Features
            .Where(f => f.Status == SnapshotFeatureStatus.Replaced && !alreadyReplaced.Contains(f.FeatureId))
            .Select(f => f.FeatureId)
            .ToHashSet();

        var released = assignments.Where(a => replacedNow.Contains(a.FeatureId)).ToList();
        foreach (var assignment in released)
        {
            assignment.ReleasedAt = now;
        }

        return released;
    }

    private static List<AffectedFeatureDto> Affected(
        MvpSnapshot snapshot, IEnumerable<Guid> featureIds, IReadOnlyList<FeatureAssignment> assignments)
    {
        var namesById = snapshot.Features.ToDictionary(f => f.FeatureId, f => f.Name);
        return featureIds
            .Select(id => new AffectedFeatureDto(id, namesById[id], AssigneeOf(id, assignments)))
            .ToList();
    }

    private static string? AssigneeOf(Guid featureId, IReadOnlyList<FeatureAssignment> assignments) =>
        assignments.FirstOrDefault(a => a.FeatureId == featureId)?.AssignedUser.DisplayName;

    // What the latest Ship Card vouched for. Read from that version's verification list, not from the snapshot: a
    // backup feature claimed after shipping turns Locked in the same version, while a shipped list stays as it was.
    private async Task<HashSet<Guid>> GetShippedFeatureIdsAsync(Guid workspaceId)
    {
        var card = (await _shipCardRepository.GetByWorkspaceIdAsync(workspaceId)).FirstOrDefault();
        if (card is null)
        {
            return [];
        }

        var list = await _verificationChecklistRepository.GetCurrentByVersionAsync(workspaceId, card.SnapshotVersion);
        return list?.Assignments.Select(a => a.FeatureId).ToHashSet() ?? [];
    }

    private async Task<List<FeatureAssignment>> GetActiveAssignmentsAsync(Guid workspaceId) =>
        (await _assignmentRepository.GetByWorkspaceIdAsync(workspaceId))
            .Where(a => a.ReleasedAt is null)
            .ToList();

    private async Task<MvpSnapshot> GetSnapshotOrThrow(Guid workspaceId) =>
        await _productDefinitionRepository.GetLatestSnapshotAsync(workspaceId)
            ?? throw new NotFoundException("MVP snapshot", workspaceId);

    private async Task<FeatureChallenge> GetChallengeOrThrow(Guid workspaceId, Guid challengeId) =>
        await _challengeRepository.GetByIdAsync(workspaceId, challengeId)
            ?? throw new NotFoundException("Feature challenge", challengeId);

    private async Task<List<int?>> GetActiveMemberSkillsAsync(Guid workspaceId) =>
        (await _workspaceMemberRepository.GetByWorkspaceIdAsync(workspaceId))
            .Where(m => m.Status == WorkspaceMemberStatus.Active)
            .Select(m => m.SkillLevel)
            .ToList();
}
