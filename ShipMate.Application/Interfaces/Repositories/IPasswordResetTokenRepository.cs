using ShipMate.Domain.Entities;

namespace ShipMate.Application.Interfaces.Repositories;

public interface IPasswordResetTokenRepository
{
    Task AddAsync(PasswordResetToken token);

    /// <summary>
    /// The newest code of a user, used or expired or not. Only this one may be accepted, so asking for several codes
    /// doesn't make one of them easier to guess.
    /// </summary>
    Task<PasswordResetToken?> GetLatestAsync(Guid userId);

    /// <summary>
    /// Looks up by the high-entropy session ticket issued after OTP verification — safe to look up
    /// globally since collisions are effectively impossible.
    /// </summary>
    Task<PasswordResetToken?> GetBySessionTicketHashAsync(string sessionTicketHash);

    /// <summary>
    /// Ends every unused code and ticket of a user, once their password has changed. Call it inside
    /// <see cref="IUserRepository.RunLockedAsync{T}"/>.
    /// </summary>
    Task InvalidateAllUnusedForUserAsync(Guid userId);
}
