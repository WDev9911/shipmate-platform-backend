using ShipMate.Domain.Common;
using ShipMate.Domain.Enums;

namespace ShipMate.Domain.Entities;

public class SnapshotFeature : BaseEntity
{
    public Guid SnapshotId { get; set; }
    public MvpSnapshot Snapshot { get; set; } = null!;

    // The Feature this was copied from. Not a foreign key: the snapshot stays valid whatever happens to it.
    public Guid FeatureId { get; set; }

    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? Scope { get; set; }
    // Null in snapshots sealed before features had acceptance criteria, and for a feature that had none.
    public string? AcceptanceCriteria { get; set; }
    public FeatureRole? Role { get; set; }
    // Null in snapshots sealed before features had a layer.
    public FeatureLayer? Layer { get; set; }
    public FeatureOrigin Origin { get; set; }
    public int Complexity { get; set; }
    public SnapshotFeatureStatus Status { get; set; } = SnapshotFeatureStatus.Locked;
}
