using AutoMapper;
using ShipMate.Application.DTOs.Auth;
using ShipMate.Application.DTOs.Users;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;

namespace ShipMate.Application.Services;

public class UserService : IUserService
{
    private readonly IUserRepository _userRepository;
    private readonly IRefreshTokenRepository _refreshTokenRepository;
    private readonly IPasswordResetTokenRepository _passwordResetTokenRepository;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IMapper _mapper;

    public UserService(
        IUserRepository userRepository,
        IRefreshTokenRepository refreshTokenRepository,
        IPasswordResetTokenRepository passwordResetTokenRepository,
        IPasswordHasher passwordHasher,
        IMapper mapper)
    {
        _userRepository = userRepository;
        _refreshTokenRepository = refreshTokenRepository;
        _passwordResetTokenRepository = passwordResetTokenRepository;
        _passwordHasher = passwordHasher;
        _mapper = mapper;
    }

    public async Task<UserDto> GetProfileAsync(Guid userId)
    {
        var user = await _userRepository.GetByIdAsync(userId)
            ?? throw new NotFoundException("User", userId);

        return _mapper.Map<UserDto>(user);
    }

    public async Task<UserDto> UpdateProfileAsync(Guid userId, UpdateProfileRequest request)
    {
        var user = await _userRepository.GetByIdAsync(userId)
            ?? throw new NotFoundException("User", userId);

        if (request.DisplayName is not null)
        {
            user.DisplayName = request.DisplayName;
        }

        if (request.NotificationPreference is not null)
        {
            user.NotificationPreference = request.NotificationPreference.Value;
        }

        user.UpdatedAt = DateTime.UtcNow;

        await _userRepository.SaveChangesAsync();

        return _mapper.Map<UserDto>(user);
    }

    public async Task ChangePasswordAsync(Guid userId, ChangePasswordRequest request)
    {
        var user = await _userRepository.GetByIdAsync(userId)
            ?? throw new NotFoundException("User", userId);

        if (!user.HasPassword || user.PasswordHash is null)
        {
            throw new NoPasswordSetException();
        }

        var checkedPasswordHash = user.PasswordHash;
        if (!_passwordHasher.Verify(request.CurrentPassword, checkedPasswordHash))
        {
            throw new IncorrectPasswordException();
        }

        var newPasswordHash = _passwordHasher.Hash(request.NewPassword);

        await _userRepository.RunLockedAsync(userId, async () =>
        {
            var current = await _userRepository.GetByIdAsync(userId)
                ?? throw new NotFoundException("User", userId);

            // Changed (or reset) since it was checked: the password given is no longer the current one.
            if (current.PasswordHash != checkedPasswordHash)
            {
                throw new IncorrectPasswordException();
            }

            current.PasswordHash = newPasswordHash;
            current.UpdatedAt = DateTime.UtcNow;

            // Same policy as ResetPasswordAsync: changing the password is security-sensitive, force re-login on every
            // device (including this one), and let no reset code or ticket from before change it again.
            await _refreshTokenRepository.RevokeAllForUserAsync(userId);
            await _passwordResetTokenRepository.InvalidateAllUnusedForUserAsync(userId);

            return await _userRepository.SaveChangesAsync();
        });
    }
}
