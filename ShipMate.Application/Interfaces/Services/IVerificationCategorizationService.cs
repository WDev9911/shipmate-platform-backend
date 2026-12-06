using ShipMate.Domain.Entities;

namespace ShipMate.Application.Interfaces.Services;

/// <summary>
/// Sorting is done in two steps, each meant to run with its own database context: the AI call takes a while, and what
/// it answers must be applied to the list as it is by then.
/// </summary>
public interface IVerificationCategorizationService
{
    /// <summary>Where the AI would put the features nobody has sorted yet. Empty when there is nothing to ask.</summary>
    Task<IReadOnlyList<AiPlacement>> ProposeAsync(Guid workspaceId, int snapshotVersion, CancellationToken cancellationToken);

    Task ApplyAsync(Guid workspaceId, int snapshotVersion, IReadOnlyList<AiPlacement> placements);
}
