using ShipMate.Domain.Enums;

namespace ShipMate.Application.DTOs.Build;

// One past submission. The analysis itself is read one submission at a time (GET submissions/{id}).
public class BuildSubmissionListItemDto
{
    public Guid Id { get; set; }
    public Guid FeatureId { get; set; }
    public Guid SubmittedByUserId { get; set; }
    public string SubmittedByName { get; set; } = string.Empty;
    public string StagingBranch { get; set; } = string.Empty;
    public string HeadSha { get; set; } = string.Empty;
    public int SnapshotVersion { get; set; }
    public BuildSubmissionStatus Status { get; set; }
    public string? FailureCode { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? AnalyzedAt { get; set; }
    public string? ApprovedSha { get; set; }
    public DateTime? ApprovedAt { get; set; }
}
