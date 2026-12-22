using ShipMate.Domain.Entities;

namespace ShipMate.Application.Interfaces.Repositories;

public interface IVerificationNeedsFixRepository
{
    /// <summary>The newest report of every feature of the workspace, about whichever code. Tracked.</summary>
    Task<List<VerificationNeedsFix>> GetByWorkspaceIdAsync(Guid workspaceId);

    Task AddAsync(VerificationNeedsFix needsFix);
    void Remove(VerificationNeedsFix needsFix);

    /// <summary>
    /// Saves everything tracked in the request. A report saved by someone else meanwhile is refused with
    /// <c>VERIFY_NEEDS_FIX_ACTIVE</c> when both were new, and with <c>VERIFY_CHECKLIST_CONFLICT</c> otherwise.
    /// </summary>
    Task<bool> SaveChangesAsync();
}
