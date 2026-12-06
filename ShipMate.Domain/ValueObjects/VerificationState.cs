using ShipMate.Domain.Entities;

namespace ShipMate.Domain.ValueObjects;

/// <summary>Why a tick or a confirmation no longer counts.</summary>
public enum VerificationGap
{
    CodeChanged,
    LeftWorkspace,
    AccountLocked
}

public record ConfirmationState(VerificationFeatureConfirmation Confirmation, VerificationGap? Gap)
{
    public bool Counted => Gap is null;
}

public record VerificationFeatureState(Guid FeatureId, IReadOnlyList<ConfirmationState> Confirmations, bool Done);

/// <summary><c>TickGap</c> is set when the check was ticked directly but that tick no longer counts.</summary>
public record VerificationItemState(
    string ItemKey, bool Done, VerificationGap? TickGap, IReadOnlyList<VerificationFeatureState> Features);

/// <summary>A Verification Checklist judged against one <see cref="VerificationContext"/>.</summary>
public record VerificationState(
    int RequiredConfirmations,
    IReadOnlyList<VerificationItemState> Items,
    IReadOnlyList<string> MissingItems,
    DateTime? CompletedAt)
{
    public bool Done => MissingItems.Count == 0;
}
