using Microsoft.EntityFrameworkCore;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Domain.Entities;

namespace ShipMate.Infrastructure.Persistence.Repositories;

public class RefreshTokenRepository : IRefreshTokenRepository
{
    private readonly AppDbContext _context;

    public RefreshTokenRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task AddAsync(RefreshToken token) =>
        await _context.RefreshTokens.AddAsync(token);

    public async Task<RefreshToken?> GetByTokenHashAsync(string tokenHash) =>
        await _context.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == tokenHash);

    public async Task<bool> TryRotateAsync(RefreshToken current, RefreshToken replacement)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync();

        // The database decides which request gets the token: a second one waits here for the first, then matches no row.
        var now = DateTime.UtcNow;
        var revoked = await _context.RefreshTokens
            .Where(t => t.Id == current.Id && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.RevokedAt, now)
                .SetProperty(t => t.ReplacedByTokenId, replacement.Id));
        if (revoked == 0)
        {
            return false;
        }

        // Added only now, so a request that lost can't store its token with a later save.
        await _context.RefreshTokens.AddAsync(replacement);
        await _context.SaveChangesAsync();
        await transaction.CommitAsync();
        return true;
    }

    public async Task EndSessionAsync(Guid tokenId)
    {
        for (Guid? next = tokenId; next is { } id;)
        {
            // Waits for a rotation of this token that is still being saved, so its replacement can't be missed below.
            var now = DateTime.UtcNow;
            var revoked = await _context.RefreshTokens
                .Where(t => t.Id == id && t.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now));
            if (revoked > 0)
            {
                return;
            }

            next = await _context.RefreshTokens
                .Where(t => t.Id == id)
                .Select(t => t.ReplacedByTokenId)
                .SingleOrDefaultAsync();
        }
    }

    public async Task<List<RefreshToken>> GetActiveTokensByUserIdAsync(Guid userId) =>
        await _context.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null && t.ExpiresAt > DateTime.UtcNow)
            .ToListAsync();

    public async Task<List<RefreshToken>> GetAllByUserIdAsync(Guid userId) =>
        await _context.RefreshTokens
            .Where(t => t.UserId == userId)
            .OrderByDescending(t => t.CreatedAt)
            .ToListAsync();
}
