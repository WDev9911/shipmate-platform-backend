namespace ShipMate.Application.DTOs.Verify;

public class CheckVerificationItemRequest
{
    public bool Checked { get; set; }

    // Optional: a line, or a link, saying what was checked. Not sent keeps the old note; blank clears it.
    public string? Note { get; set; }
}

public class SetVerificationItemApplicabilityRequest
{
    public bool Applicable { get; set; }

    // Required when skipping a check, so the next reader knows why.
    public string? Reason { get; set; }
}

public class ConfirmVerificationFeatureRequest
{
    // What was tried on the running product, 10 to 500 characters.
    public string? Note { get; set; }
}

public class MoveVerificationFeatureRequest
{
    public string ItemKey { get; set; } = string.Empty;
}
