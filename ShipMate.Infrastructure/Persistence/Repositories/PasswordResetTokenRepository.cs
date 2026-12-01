using Microsoft.EntityFrameworkCore;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Domain.Entities;

namespace ShipMate.Infrastructure.Persistence.Repositories;

public class PasswordResetTokenRepository : IPasswordResetTokenRepository
{
    private readonly AppDbContext _context;

    public PasswordResetTokenRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task AddAsync(PasswordResetToken token) =>
        await _context.PasswordResetTokens.AddAsync(token);

    public async Task<PasswordResetToken?> GetLatestAsync(Guid userId) =>
        await _context.PasswordResetTokens
            .Where(t => t.UserId == userId)
            .OrderByDescending(t => t.CreatedAt)
            .ThenByDescending(t => t.Id) // Codes requested at once can have the same time: always pick the same one.
            .FirstOrDefaultAsync();

    public async Task<PasswordResetToken?> GetBySessionTicketHashAsync(string sessionTicketHash) =>
        await _context.PasswordResetTokens.FirstOrDefaultAsync(t => t.SessionTicketHash == sessionTicketHash);

    public async Task InvalidateAllUnusedForUserAsync(Guid userId)
    {
        var now = DateTime.UtcNow;
        await _context.PasswordResetTokens
            .Where(t => t.UserId == userId && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now));
    }
}
