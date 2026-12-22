using ShipMate.Domain.Enums;

namespace ShipMate.Application.DTOs.Verify;

/// <summary>One member's word that a feature works.</summary>
public class VerificationConfirmationDto
{
    public Guid UserId { get; set; }
    public string Note { get; set; } = string.Empty;
    public DateTime ConfirmedAt { get; set; }

    // "self" when the member wrote the approved code, "cross" when someone else did; null while no code is approved.
    public string? Kind { get; set; }

    public bool Counted { get; set; }

    // "code_changed", "left_workspace" or "account_locked" when it is not counted.
    public string? NotCountedReason { get; set; }
}

/// <summary>A locked feature listed under one check.</summary>
public class VerificationFeatureDto
{
    public Guid FeatureId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? AcceptanceCriteria { get; set; }
    public FeatureLayer? Layer { get; set; }

    // "not_submitted", "in_progress" or "approved": where its newest submission stands.
    public string BuildStatus { get; set; } = string.Empty;

    public Guid? AuthorUserId { get; set; }

    // "default", "ai" or "manager".
    public string AssignedBy { get; set; } = string.Empty;
    public string? AiReason { get; set; }

    public bool Done { get; set; }
    public List<VerificationConfirmationDto> Confirmations { get; set; } = new();

    // The report about the code approved now, or null. Always in the JSON.
    public NeedsFixDto? NeedsFix { get; set; }
}

public class VerificationItemDto
{
    public string Key { get; set; } = string.Empty;
    public bool Applicable { get; set; }
    public string? NotApplicableReason { get; set; }

    // The direct tick, used by a check that has no features.
    public bool Checked { get; set; }
    public string? Note { get; set; }
    public Guid? CheckedByUserId { get; set; }
    public DateTime? CheckedAt { get; set; }

    public bool Done { get; set; }

    // The tick is there but no longer counts, for the reason given.
    public bool Stale { get; set; }
    public string? NotCountedReason { get; set; }

    public List<VerificationFeatureDto> Features { get; set; } = new();
}

/// <summary>Facts shown next to the checklist. None of them blocks anything.</summary>
public class VerificationInfoDto
{
    // Open drift alerts on the features this version has locked.
    public int OpenDriftCount { get; set; }

    // Locked features whose newest submission was approved, out of all the locked ones.
    public int ApprovedFeatures { get; set; }
    public int LockedFeatures { get; set; }
}

public class VerificationChecklistDto
{
    public int Version { get; set; }
    public bool AllItemsChecked { get; set; }
    public DateTime? CompletedAt { get; set; }
    public List<string> MissingItems { get; set; } = new();

    // How many different members have to confirm each feature, and whether there is only one to do it.
    public int RequiredConfirmations { get; set; }
    public bool SoloWorkspace { get; set; }

    public bool Shipped { get; set; }

    // Only the newest version that is not shipped yet can be edited.
    public bool Writable { get; set; }

    public List<VerificationItemDto> Items { get; set; } = new();
    public VerificationInfoDto Info { get; set; } = new();
}

public class VerificationChecklistSummaryDto
{
    public int Version { get; set; }
    public bool IsLatest { get; set; }
    public bool AllItemsChecked { get; set; }
    public int MissingCount { get; set; }
    public DateTime? CompletedAt { get; set; }
}

/// <summary>What SHIP and NBA need to know about one version's checklist, without reading its tables.</summary>
public record VerificationReadiness(
    bool Exists,
    bool AllItemsChecked,
    IReadOnlyList<string> MissingItems,
    DateTime? CompletedAt,
    Guid? ChecklistId,
    int ConfirmationCount = 0)
{
    // A version without a checklist can't be shipped.
    public static readonly VerificationReadiness Missing = new(false, false, [], null, null);
}
