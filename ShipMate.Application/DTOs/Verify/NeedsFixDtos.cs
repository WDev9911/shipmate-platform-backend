namespace ShipMate.Application.DTOs.Verify;

/// <summary>A report that a feature does not work as approved. Null on a feature when there is none about its approved code.</summary>
public class NeedsFixDto
{
    public Guid ReportedByUserId { get; set; }
    public string Note { get; set; } = string.Empty;
    public DateTime ReportedAt { get; set; }
    public string? ApprovedSha { get; set; }

    // Set once a Manager dismissed it; a dismissed report is still shown, a withdrawn one is gone.
    public Guid? DismissedByUserId { get; set; }
    public string? DismissedReason { get; set; }
    public bool DismissedBySelf { get; set; }
}

public class ReportNeedsFixRequest
{
    // What did not work, 10 to 500 characters.
    public string Note { get; set; } = string.Empty;
}

public class DismissNeedsFixRequest
{
    // Why the report does not hold, 10 to 500 characters.
    public string Reason { get; set; } = string.Empty;
}
