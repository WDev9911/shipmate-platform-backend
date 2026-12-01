using ShipMate.Domain.Entities;

namespace ShipMate.Application.Interfaces.Repositories;

public interface IEmailVerificationTokenRepository
{
    Task AddAsync(EmailVerificationToken token);

    /// <summary>
    /// The newest code of a user, used or expired or not. Only this one may be accepted, so asking for several codes
    /// doesn't make one of them easier to guess.
    /// </summary>
    Task<EmailVerificationToken?> GetLatestAsync(Guid userId);

    /// <summary>
    /// Marks every unused token for this user as used, so resending a code can't leave multiple
    /// valid codes alive at once.
    /// </summary>
    Task InvalidateAllUnusedForUserAsync(Guid userId);
}
