using ShipMate.Domain.Common;

namespace ShipMate.Domain.Entities;

/// <summary>
/// A member says a feature does not work as approved, while VERIFY is under way. It is about the feature's code, not
/// one version's list: it holds for the approved commit it was reported on, and means nothing once a newer commit of
/// the feature is approved. While it holds, nobody can confirm the feature and it does not count as verified.
///
/// A feature keeps only its newest report: a new one takes the place of a dismissed one or one about older code. The
/// audit trail keeps every report, withdrawal and dismissal.
/// </summary>
public class VerificationNeedsFix : BaseEntity
{
    public const int MinimumTextLength = 10;
    public const int MaximumTextLength = 500;
    public const int ApprovedShaMaxLength = 64;

    public Guid WorkspaceId { get; set; }
    public Workspace Workspace { get; set; } = null!;

    // The feature as locked in the snapshots; not a foreign key, like the snapshot's own copies.
    public Guid FeatureId { get; set; }

    public Guid ReportedByUserId { get; set; }
    public string Note { get; set; } = string.Empty;
    public DateTime ReportedAt { get; set; }

    // The approved commit the report is about.
    public string ApprovedSha { get; set; } = string.Empty;

    public Guid? DismissedByUserId { get; set; }
    public string? DismissedReason { get; set; }
    public DateTime? DismissedAt { get; set; }

    // The Manager who dismissed it wrote the approved code themselves.
    public bool DismissedBySelf { get; set; }

    // Raised by every change; a save is accepted only if nobody changed the report since it was read.
    public int Revision { get; private set; }

    /// <summary>About the code approved now: a report about older code is shown as if there were none.</summary>
    public bool IsAbout(string? approvedSha) =>
        approvedSha is not null && string.Equals(ApprovedSha, approvedSha, StringComparison.OrdinalIgnoreCase);

    /// <summary>Still holds: about the code approved now, and nobody dismissed it.</summary>
    public bool IsActiveFor(string? approvedSha) => DismissedAt is null && IsAbout(approvedSha);

    public void Report(Guid userId, string note, string approvedSha, DateTime now)
    {
        ReportedByUserId = userId;
        Note = note;
        ReportedAt = now;
        ApprovedSha = approvedSha;
        DismissedByUserId = null;
        DismissedReason = null;
        DismissedAt = null;
        DismissedBySelf = false;
        Revision++;
    }

    public void Dismiss(Guid userId, string reason, bool bySelf, DateTime now)
    {
        DismissedByUserId = userId;
        DismissedReason = reason;
        DismissedAt = now;
        DismissedBySelf = bySelf;
        Revision++;
    }
}
