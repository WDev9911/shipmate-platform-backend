using AutoMapper;
using ShipMate.Application.DTOs.ProductDefinitions;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Domain.Common;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Domain.Policies;

namespace ShipMate.Application.Services;

public class LockService : ILockService
{
    private const int FirstVersion = 1;

    private readonly IProductDefinitionRepository _productDefinitionRepository;
    private readonly IWorkspaceMemberRepository _workspaceMemberRepository;
    private readonly IWorkspaceAccessGuard _workspaceAccessGuard;
    private readonly IAuditTrail _auditTrail;
    private readonly IVerificationChecklistRepository _verificationChecklistRepository;
    private readonly IVerificationCategorizationQueue _categorizationQueue;
    private readonly IWorkspaceNotifier _notifier;
    private readonly IMapper _mapper;

    public LockService(
        IProductDefinitionRepository productDefinitionRepository,
        IWorkspaceMemberRepository workspaceMemberRepository,
        IWorkspaceAccessGuard workspaceAccessGuard,
        IAuditTrail auditTrail,
        IVerificationChecklistRepository verificationChecklistRepository,
        IVerificationCategorizationQueue categorizationQueue,
        IMapper mapper,
        IWorkspaceNotifier notifier)
    {
        _notifier = notifier;
        _productDefinitionRepository = productDefinitionRepository;
        _workspaceMemberRepository = workspaceMemberRepository;
        _workspaceAccessGuard = workspaceAccessGuard;
        _auditTrail = auditTrail;
        _verificationChecklistRepository = verificationChecklistRepository;
        _categorizationQueue = categorizationQueue;
        _mapper = mapper;
    }

    public async Task<LockGateDto> CheckAsync(Guid userId, Guid workspaceId)
    {
        var workspace = await _workspaceAccessGuard.GetWorkspaceAsMemberAsync(userId, workspaceId);

        var productDefinition = await GetDefinitionOrThrow(workspaceId);
        var (_, gate, _) = await EvaluateAsync(productDefinition, workspace.ComplexityBudgetPerDeveloper);
        return LockGateDto.From(gate);
    }

    public async Task<MvpSnapshotDto> LockAsync(Guid userId, Guid workspaceId)
    {
        var workspace = await _workspaceAccessGuard.GetWritableWorkspaceAsManagerAsync(userId, workspaceId);

        var productDefinition = await GetDefinitionOrThrow(workspaceId);
        if (productDefinition.IsLocked)
        {
            throw new ProductDefinitionLockedException();
        }

        if (productDefinition.Status != ProductDefinitionStatus.ReadyForLock)
        {
            throw new ProductDefinitionNotReadyForLockException();
        }

        // The status may be older than a condition: a definition marked ready before acceptance criteria were required.
        var readiness = ProductDefinitionReadinessPolicy.Evaluate(productDefinition);
        if (!readiness.IsReady)
        {
            throw new ProductDefinitionNotReadyException(
                ProductDefinitionReadinessDto.From(readiness, productDefinition.Features));
        }

        var (included, gate, devCount) = await EvaluateAsync(productDefinition, workspace.ComplexityBudgetPerDeveloper);
        if (!gate.IsPassed)
        {
            throw new LockGateFailedException(LockGateDto.From(gate));
        }

        var snapshot = new MvpSnapshot
        {
            WorkspaceId = workspaceId,
            Version = FirstVersion,
            DevCountAtLock = devCount,
            CreatedByUserId = userId
        };

        foreach (var feature in included)
        {
            snapshot.Features.Add(new SnapshotFeature
            {
                FeatureId = feature.Id,
                Name = feature.Name,
                Description = feature.Description,
                Scope = feature.Scope,
                AcceptanceCriteria = feature.AcceptanceCriteria,
                Role = feature.Role,
                Layer = feature.Layer,
                Origin = feature.Origin,
                Complexity = feature.Complexity!.Value,
                Status = SnapshotFeatureStatus.Locked
            });

            foreach (var dependency in feature.Dependencies)
            {
                snapshot.Dependencies.Add(new SnapshotDependency
                {
                    FeatureId = feature.Id,
                    DependsOnFeatureId = dependency.DependsOnFeatureId
                });
            }
        }

        snapshot.Hash = MvpSnapshotHasher.Compute(snapshot);
        await _productDefinitionRepository.AddSnapshotAsync(snapshot);

        // VERIFY needs a list for every version, the first one included.
        await _verificationChecklistRepository.AddAsync(VerificationChecklist.CreateFor(snapshot));

        // Written in the same save as the snapshot, so the first Lock can't exist without its record.
        await _auditTrail.AppendAsync(workspaceId, AuditTypes.SnapshotLocked, userId, new
        {
            version = snapshot.Version,
            hash = snapshot.Hash,
            featureCount = included.Count,
            deadline = workspace.LaunchDeadline
        });

        var now = DateTime.UtcNow;
        productDefinition.MarkLocked(now);

        // SHIP measures Time-to-Ship from here and compares the deadline with this one, so both are written once and
        // never moved.
        if (workspace.FirstLockedAt is null)
        {
            workspace.FirstLockedAt = now;
            workspace.LockedDeadline = workspace.LaunchDeadline;
        }

        await _productDefinitionRepository.SaveChangesAsync();

        // Only once the list is saved: the AI sorts its features under the five checks in the background.
        _categorizationQueue.Enqueue(workspaceId, snapshot.Version);
        await _notifier.PublishAsync(workspaceId, WorkspaceEvents.ScopeLocked, new { version = snapshot.Version });

        return _mapper.Map<MvpSnapshotDto>(snapshot);
    }

    public async Task<MvpSnapshotDto> GetLatestSnapshotAsync(Guid userId, Guid workspaceId)
    {
        await _workspaceAccessGuard.GetWorkspaceAsMemberAsync(userId, workspaceId);

        var snapshot = await _productDefinitionRepository.GetLatestSnapshotAsync(workspaceId)
            ?? throw new NotFoundException("MVP snapshot", workspaceId);

        return _mapper.Map<MvpSnapshotDto>(snapshot);
    }

    private async Task<ProductDefinition> GetDefinitionOrThrow(Guid workspaceId)
    {
        var productDefinition = await _productDefinitionRepository.GetByWorkspaceIdAsync(workspaceId);
        if (productDefinition is null
            || !await _productDefinitionRepository.HasSuccessfulAnalysisRunAsync(productDefinition.Id))
        {
            throw new ProductDefinitionNotAnalyzedException();
        }

        return productDefinition;
    }

    private async Task<(List<Feature> Included, LockGateResult Gate, int DevCount)> EvaluateAsync(
        ProductDefinition productDefinition, int budgetPerDeveloper)
    {
        var included = productDefinition.Features
            .Where(f => f.Status == FeatureStatus.Included)
            .OrderBy(f => f.Position)
            .ToList();

        var members = await _workspaceMemberRepository.GetByWorkspaceIdAsync(productDefinition.WorkspaceId);
        var skills = members
            .Where(m => m.Status == WorkspaceMemberStatus.Active)
            .Select(m => m.SkillLevel)
            .ToList();

        return (included, LockGatePolicy.Evaluate(included, skills, budgetPerDeveloper), skills.Count);
    }
}
