namespace ShipMate.Application.DTOs.Build;

public class BuildSubmissionQuery
{
    public Guid? FeatureId { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}
