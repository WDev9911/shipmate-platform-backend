using ShipMate.Domain.Entities;

namespace ShipMate.Application.Interfaces.Repositories;

public interface IFeatureAssignmentRepository
{
    Task<List<FeatureAssignment>> GetByWorkspaceIdAsync(Guid workspaceId);

    /// <summary>
    /// Saves the assignment, or returns false when the feature already has one. Atomic in the database,
    /// so of several simultaneous claims exactly one wins.
    /// </summary>
    Task<bool> TryAddAsync(FeatureAssignment assignment);

    /// <summary>
    /// The assignments still held whose branch has this name, in every workspace, with their workspace and developer.
    /// A released assignment keeps its branch name, so it is left out.
    /// </summary>
    Task<List<FeatureAssignment>> GetHeldByBranchNameAsync(string branchName);

    /// <summary>
    /// The commit the Bot last moved the assignment's branch to, read from the database now: an approval that finished
    /// after the assignment was loaded is already in it.
    /// </summary>
    Task<string?> GetLastApprovedShaAsync(Guid assignmentId);

    /// <summary>
    /// Writes why a push was not submitted, straight to the row and nothing else: a refused submit may have left changes
    /// that must not be saved with it. Does nothing once the holder changed or the commit got submitted meanwhile.
    /// </summary>
    Task RecordAutoSubmitIssueAsync(Guid assignmentId, Guid holderId, string code, string commitSha, DateTime at);

    /// <summary>
    /// Forgets why a push of this commit, or any push before the submit began, was not submitted. Straight to the row:
    /// it may have been written after the row was read. A newer push recorded during the submit keeps its reason.
    /// </summary>
    Task ClearAutoSubmitIssueAsync(Guid assignmentId, string submittedSha, DateTime submitStartedAt);

    Task<bool> SaveChangesAsync();
}
