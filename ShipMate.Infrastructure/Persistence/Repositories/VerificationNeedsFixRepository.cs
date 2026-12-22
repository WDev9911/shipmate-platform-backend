using Microsoft.EntityFrameworkCore;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Domain.Entities;

namespace ShipMate.Infrastructure.Persistence.Repositories;

public class VerificationNeedsFixRepository : IVerificationNeedsFixRepository
{
    private readonly AppDbContext _context;

    public VerificationNeedsFixRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<List<VerificationNeedsFix>> GetByWorkspaceIdAsync(Guid workspaceId) =>
        await _context.VerificationNeedsFixes.Where(n => n.WorkspaceId == workspaceId).ToListAsync();

    public async Task AddAsync(VerificationNeedsFix needsFix) =>
        await _context.VerificationNeedsFixes.AddAsync(needsFix);

    public void Remove(VerificationNeedsFix needsFix) =>
        _context.VerificationNeedsFixes.Remove(needsFix);

    public async Task<bool> SaveChangesAsync()
    {
        try
        {
            return await _context.SaveChangesAsync() > 0;
        }
        catch (DbUpdateException ex) when (UniqueViolation.Matches(ex, UniqueViolation.NeedsFixFeatureIndex))
        {
            throw new VerificationNeedsFixActiveException();
        }
    }
}
