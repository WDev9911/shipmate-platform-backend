using ShipMate.Domain.Enums;

namespace ShipMate.Application.DTOs.ProductDefinitions;

public class UpdateCommittedFeatureRequest
{
    // True partial update: a field left null means "don't change it".
    public string? Name { get; set; }
    public string? Description { get; set; }
    public FeatureLayer? Layer { get; set; }
}
