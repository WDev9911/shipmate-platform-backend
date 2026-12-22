using ShipMate.Application.DTOs.Verify;

namespace ShipMate.Application.Interfaces.Services;

public interface IVerificationService
{
    /// <summary>The workspace's checklists, newest version first.</summary>
    Task<List<VerificationChecklistSummaryDto>> GetAllAsync(Guid userId, Guid workspaceId);

    Task<VerificationChecklistDto> GetAsync(Guid userId, Guid workspaceId, int version);

    /// <summary>Ticks or unticks a check that has no features.</summary>
    Task<VerificationChecklistDto> CheckItemAsync(
        Guid userId, Guid workspaceId, int version, string itemKey, CheckVerificationItemRequest request);

    /// <summary>Manager only: skip a check that doesn't fit the product, or bring it back.</summary>
    Task<VerificationChecklistDto> SetApplicabilityAsync(
        Guid userId, Guid workspaceId, int version, string itemKey, SetVerificationItemApplicabilityRequest request);

    /// <summary>The member says a feature works. Its code has to be approved and in the default branch.</summary>
    Task<VerificationChecklistDto> ConfirmFeatureAsync(
        Guid userId, Guid workspaceId, int version, Guid featureId, ConfirmVerificationFeatureRequest request);

    /// <summary>The member takes back their own confirmation.</summary>
    Task<VerificationChecklistDto> WithdrawFeatureAsync(Guid userId, Guid workspaceId, int version, Guid featureId);

    /// <summary>Manager only: list a feature under another check.</summary>
    Task<VerificationChecklistDto> MoveFeatureAsync(
        Guid userId, Guid workspaceId, int version, Guid featureId, MoveVerificationFeatureRequest request);

    /// <summary>
    /// For SHIP and NBA. It checks nobody's access: the caller has already done that.
    /// A version without a checklist comes back as <see cref="VerificationReadiness.Missing"/>.
    /// </summary>
    Task<VerificationReadiness> GetReadinessAsync(Guid workspaceId, int version);

    /// <summary>A member says the feature does not work as approved; it can't be confirmed while the report holds.</summary>
    Task<NeedsFixDto> ReportNeedsFixAsync(Guid userId, Guid workspaceId, Guid featureId, ReportNeedsFixRequest request);

    /// <summary>The member who reported it takes the report back.</summary>
    Task WithdrawNeedsFixAsync(Guid userId, Guid workspaceId, Guid featureId);

    /// <summary>A Manager says the report does not hold.</summary>
    Task<NeedsFixDto> DismissNeedsFixAsync(Guid userId, Guid workspaceId, Guid featureId, DismissNeedsFixRequest request);
}
