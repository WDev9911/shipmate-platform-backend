using ShipMate.Application.DTOs.ProductDefinitions;

namespace ShipMate.Application.Exceptions;

// A score is for the work of one side, so the side has to be known first: setting it later would drop the score.
public class FeatureLayerMissingException : AppException
{
    public override string ErrorCode => "FEATURE_LAYER_MISSING";
    public override int StatusCode => 409;

    public IReadOnlyList<FeatureReferenceDto> Features { get; }

    public override object Details => new { Features };

    public FeatureLayerMissingException(IReadOnlyList<FeatureReferenceDto> features)
        : base("Say whether each feature is frontend or backend before scoring its complexity.")
    {
        Features = features;
    }
}
