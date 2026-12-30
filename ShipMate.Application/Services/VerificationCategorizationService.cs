using ShipMate.Application.Ai.Verify;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;

namespace ShipMate.Application.Services;

public class VerificationCategorizationService : IVerificationCategorizationService
{
    private readonly IVerificationChecklistRepository _checklistRepository;
    private readonly IShipCardRepository _shipCardRepository;
    private readonly IAiGateway _aiGateway;
    private readonly IWorkspaceNotifier _notifier;

    public VerificationCategorizationService(
        IVerificationChecklistRepository checklistRepository,
        IShipCardRepository shipCardRepository,
        IAiGateway aiGateway,
        IWorkspaceNotifier notifier)
    {
        _notifier = notifier;
        _checklistRepository = checklistRepository;
        _shipCardRepository = shipCardRepository;
        _aiGateway = aiGateway;
    }

    public async Task<IReadOnlyList<AiPlacement>> ProposeAsync(
        Guid workspaceId, int snapshotVersion, CancellationToken cancellationToken)
    {
        // Not tracked: nothing read here is what gets changed later.
        var checklist = await _checklistRepository.GetCurrentByVersionAsync(workspaceId, snapshotVersion);
        if (checklist is null || !await IsWritableAsync(workspaceId, snapshotVersion))
        {
            return [];
        }

        var waiting = checklist.Assignments
            .Where(a => a.AssignedBy == VerificationAssignedBy.Default)
            .Select(a => a.FeatureId)
            .ToHashSet();
        var features = checklist.MvpSnapshot.Features
            .Where(f => waiting.Contains(f.FeatureId))
            .OrderBy(f => f.Name)
            .ToList();

        return features.Count == 0
            ? []
            : await VerificationCategoryClient.SortAsync(_aiGateway, features, cancellationToken);
    }

    public async Task ApplyAsync(Guid workspaceId, int snapshotVersion, IReadOnlyList<AiPlacement> placements)
    {
        var checklist = await _checklistRepository.GetByVersionAsync(workspaceId, snapshotVersion);
        if (checklist is null || !await IsWritableAsync(workspaceId, snapshotVersion))
        {
            return;
        }

        if (checklist.PlaceByAi(placements, DateTime.UtcNow))
        {
            await _checklistRepository.SaveChangesAsync();
            await _notifier.PublishAsync(workspaceId, WorkspaceEvents.VerificationUpdated, new { version = snapshotVersion });
        }
    }

    // A newer version may have been made, or this one shipped, while the AI was thinking.
    private async Task<bool> IsWritableAsync(Guid workspaceId, int snapshotVersion) =>
        !await _shipCardRepository.ExistsAsync(workspaceId, snapshotVersion)
        && await _checklistRepository.GetLatestVersionAsync(workspaceId) <= snapshotVersion;
}
