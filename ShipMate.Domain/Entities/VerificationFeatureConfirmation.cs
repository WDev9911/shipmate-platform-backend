namespace ShipMate.Domain.Entities;

/// <summary>
/// One member saying they tried one feature on the running product and it worked. Identified by its list, its feature
/// and the member.
/// </summary>
public class VerificationFeatureConfirmation
{
    public Guid ChecklistId { get; set; }
    public Guid FeatureId { get; set; }
    public Guid UserId { get; set; }

    // The approved commit that was tried. Once the feature is approved again with other code, this stops counting.
    public string ApprovedSha { get; set; } = string.Empty;

    public string Note { get; set; } = string.Empty;
    public DateTime ConfirmedAt { get; set; }
}
