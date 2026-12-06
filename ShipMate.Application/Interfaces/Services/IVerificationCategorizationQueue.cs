namespace ShipMate.Application.Interfaces.Services;

public interface IVerificationCategorizationQueue
{
    /// <summary>Asks for the features of a new version's checklist to be sorted by the AI, later and in the background.</summary>
    void Enqueue(Guid workspaceId, int snapshotVersion);
}
