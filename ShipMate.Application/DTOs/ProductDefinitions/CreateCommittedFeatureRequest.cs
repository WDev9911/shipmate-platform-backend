using ShipMate.Domain.Enums;

namespace ShipMate.Application.DTOs.ProductDefinitions;

public class CreateCommittedFeatureRequest
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;

    // Optional: left empty, the AI analysis decides it.
    public FeatureLayer? Layer { get; set; }
}
