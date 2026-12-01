using ShipMate.Domain.Entities;

namespace ShipMate.Application.Interfaces.Repositories;

public interface IRefreshTokenRepository
{
    Task AddAsync(RefreshToken token);
    Task<RefreshToken?> GetByTokenHashAsync(string tokenHash);

    /// <summary>
    /// Revokes <paramref name="current"/> and stores <paramref name="replacement"/>, both or neither.
    /// False, with nothing stored, when <paramref name="current"/> was already revoked by another request.
    /// </summary>
    Task<bool> TryRotateAsync(RefreshToken current, RefreshToken replacement);

    /// <summary>
    /// Ends the session a token belongs to: revokes it or, if it was rotated, the token that replaced it and is still valid.
    /// Does nothing when the session has already ended. Other sessions of the user are left alone.
    /// </summary>
    Task EndSessionAsync(Guid tokenId);

    Task<List<RefreshToken>> GetActiveTokensByUserIdAsync(Guid userId);

    /// <summary>Every session (active, expired, revoked) for a user, newest first — used for login history.</summary>
    Task<List<RefreshToken>> GetAllByUserIdAsync(Guid userId);
}
