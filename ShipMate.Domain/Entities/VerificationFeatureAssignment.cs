using ShipMate.Domain.Enums;

namespace ShipMate.Domain.Entities;

/// <summary>
/// Which check of a <see cref="VerificationChecklist"/> a locked feature is tried under. Identified by its list and
/// its feature: a feature sits under exactly one check.
/// </summary>
public class VerificationFeatureAssignment
{
    public Guid ChecklistId { get; set; }
    public Guid FeatureId { get; set; }

    public string ItemKey { get; set; } = string.Empty;
    public VerificationAssignedBy AssignedBy { get; set; } = VerificationAssignedBy.Default;

    // Why the AI chose this check; empty when it did not choose.
    public string? AiReason { get; set; }
}
