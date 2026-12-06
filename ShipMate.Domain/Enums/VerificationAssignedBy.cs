namespace ShipMate.Domain.Enums;

/// <summary>Who put a feature under the check it is listed in.</summary>
public enum VerificationAssignedBy
{
    // Where every feature starts, under the main user journey.
    Default,

    Ai,

    // A Manager chose the place; nothing else moves it afterwards.
    Manager
}
