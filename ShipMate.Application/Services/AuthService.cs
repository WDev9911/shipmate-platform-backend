using AutoMapper;
using Microsoft.Extensions.Configuration;
using ShipMate.Application.DTOs.Auth;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Security;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Domain.Policies;

namespace ShipMate.Application.Services;

public class AuthService : IAuthService
{
    private readonly IUserRepository _userRepository;
    private readonly IEmailVerificationTokenRepository _emailVerificationTokenRepository;
    private readonly IPasswordResetTokenRepository _passwordResetTokenRepository;
    private readonly IRefreshTokenRepository _refreshTokenRepository;
    private readonly IGitHubConnectionRepository _gitHubConnectionRepository;
    private readonly IWorkspaceRepository _workspaceRepository;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IEmailSender _emailSender;
    private readonly IJwtTokenService _jwtTokenService;
    private readonly IGitHubOAuthService _gitHubOAuthService;
    private readonly IEncryptionService _encryptionService;
    private readonly IMapper _mapper;
    private readonly IConfiguration _configuration;

    public AuthService(
        IUserRepository userRepository,
        IEmailVerificationTokenRepository emailVerificationTokenRepository,
        IPasswordResetTokenRepository passwordResetTokenRepository,
        IRefreshTokenRepository refreshTokenRepository,
        IGitHubConnectionRepository gitHubConnectionRepository,
        IWorkspaceRepository workspaceRepository,
        IPasswordHasher passwordHasher,
        IEmailSender emailSender,
        IJwtTokenService jwtTokenService,
        IGitHubOAuthService gitHubOAuthService,
        IEncryptionService encryptionService,
        IMapper mapper,
        IConfiguration configuration)
    {
        _userRepository = userRepository;
        _emailVerificationTokenRepository = emailVerificationTokenRepository;
        _passwordResetTokenRepository = passwordResetTokenRepository;
        _refreshTokenRepository = refreshTokenRepository;
        _gitHubConnectionRepository = gitHubConnectionRepository;
        _workspaceRepository = workspaceRepository;
        _passwordHasher = passwordHasher;
        _emailSender = emailSender;
        _jwtTokenService = jwtTokenService;
        _gitHubOAuthService = gitHubOAuthService;
        _encryptionService = encryptionService;
        _mapper = mapper;
        _configuration = configuration;
    }

    public async Task RegisterAsync(RegisterRequest request)
    {
        var existingUser = await _userRepository.GetByEmailAsync(request.Email);
        if (existingUser is not null)
        {
            throw new EmailAlreadyExistsException();
        }

        var user = new User
        {
            Email = request.Email,
            PasswordHash = _passwordHasher.Hash(request.Password),
            HasPassword = true,
            DisplayName = request.DisplayName,
            IsEmailVerified = false,
            Role = UserRole.Developer,
            Status = UserStatus.Active
        };
        await _userRepository.AddAsync(user);

        var (code, codeHash) = SecureTokenGenerator.GenerateNumericCode();
        var verificationToken = new EmailVerificationToken
        {
            UserId = user.Id,
            TokenHash = codeHash,
            ExpiresAt = DateTime.UtcNow.AddMinutes(15)
        };
        await _emailVerificationTokenRepository.AddAsync(verificationToken);

        await _userRepository.SaveChangesAsync();

        await SendVerificationEmailAsync(
            user.Email,
            "Verify your ShipMate account",
            $"""
             <p>Hi {user.DisplayName},</p>
             <p>Your verification code is:</p>
             <h2>{code}</h2>
             <p>This code expires in 15 minutes.</p>
             """);
    }

    // The account and its code are already saved when this runs, so a failed send says so instead of surfacing as a 500:
    // the user asks for a new code. (Forgot-password swallows the failure instead, to not reveal whether the account exists.)
    private async Task SendVerificationEmailAsync(string toEmail, string subject, string htmlBody)
    {
        try
        {
            await _emailSender.SendAsync(toEmail, subject, htmlBody);
        }
        catch (Exception) // Also a timeout, which HttpClient reports as a TaskCanceledException.
        {
            throw new EmailDeliveryFailedException();
        }
    }

    public async Task<AuthResponse> VerifyEmailAsync(VerifyEmailRequest request)
    {
        var user = await _userRepository.GetByEmailAsync(request.Email)
            ?? throw new InvalidOrExpiredTokenException();

        var codeHash = SecureTokenGenerator.Hash(request.Code);

        var response = await _userRepository.RunLockedAsync(user.Id, async () =>
        {
            var current = await _userRepository.GetByIdAsync(user.Id)
                ?? throw new InvalidOrExpiredTokenException();
            var verificationToken = await _emailVerificationTokenRepository.GetLatestAsync(current.Id);

            if (verificationToken is null || verificationToken.UsedAt is not null || verificationToken.ExpiresAt < DateTime.UtcNow
                || !await AcceptCodeAsync(current, verificationToken.TokenHash, codeHash))
            {
                return null;
            }

            // Checked after the code, so only someone holding a valid code learns the account is locked.
            if (current.Status != UserStatus.Active)
            {
                throw new AccountLockedException();
            }

            current.IsEmailVerified = true;
            current.EmailVerifiedAt = DateTime.UtcNow;
            current.UpdatedAt = DateTime.UtcNow;

            verificationToken.UsedAt = DateTime.UtcNow;

            return await StartSessionAsync(current, deviceInfo: null);
        });

        return response ?? throw new InvalidOrExpiredTokenException();
    }

    // For a code that can still be used; call it while the account is locked. A wrong one is counted and saved, so the
    // locked work must then return, not throw: an exception would undo the count. The answer is the same whether the
    // code is wrong or the account is blocked, so it doesn't tell a stranger that the account exists.
    private async Task<bool> AcceptCodeAsync(User user, string storedHash, string enteredHash)
    {
        var now = DateTime.UtcNow;
        if (OtpAttemptPolicy.IsBlocked(user.OtpFailedAttempts, user.OtpWindowEndsAt, now))
        {
            return false;
        }

        if (storedHash != enteredHash)
        {
            (user.OtpFailedAttempts, user.OtpWindowEndsAt) =
                OtpAttemptPolicy.AfterFailure(user.OtpFailedAttempts, user.OtpWindowEndsAt, now);
            await _userRepository.SaveChangesAsync();
            return false;
        }

        // Saved by the caller, together with what the code allows.
        user.OtpFailedAttempts = 0;
        user.OtpWindowEndsAt = null;
        return true;
    }

    public async Task ResendVerificationAsync(ResendVerificationRequest request)
    {
        var user = await _userRepository.GetByEmailAsync(request.Email);

        // Same non-revealing behavior as ForgotPassword: silently no-op if the account doesn't
        // exist or is already verified — resending would be meaningless or would leak status.
        if (user is null || user.IsEmailVerified)
        {
            return;
        }

        // Invalidate any still-unused code so only the newest one can ever be valid.
        await _emailVerificationTokenRepository.InvalidateAllUnusedForUserAsync(user.Id);

        var (code, codeHash) = SecureTokenGenerator.GenerateNumericCode();
        var verificationToken = new EmailVerificationToken
        {
            UserId = user.Id,
            TokenHash = codeHash,
            ExpiresAt = DateTime.UtcNow.AddMinutes(15)
        };
        await _emailVerificationTokenRepository.AddAsync(verificationToken);

        await _userRepository.SaveChangesAsync();

        await SendVerificationEmailAsync(
            user.Email,
            "Verify your ShipMate account",
            $"""
             <p>Hi {user.DisplayName},</p>
             <p>Your new verification code is:</p>
             <h2>{code}</h2>
             <p>This code expires in 15 minutes.</p>
             """);
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest request, string? deviceInfo)
    {
        var user = await _userRepository.GetByEmailAsync(request.Email);
        if (user is null || user.PasswordHash is null)
        {
            throw new InvalidCredentialsException();
        }

        // The password goes first: the state of an account is only told to someone who knows its password.
        var checkedPasswordHash = user.PasswordHash;
        if (!_passwordHasher.Verify(request.Password, checkedPasswordHash))
        {
            throw new InvalidCredentialsException();
        }

        if (user.Status != UserStatus.Active)
        {
            throw new AccountLockedException();
        }

        if (!user.IsEmailVerified)
        {
            throw new EmailNotVerifiedException();
        }

        return await SignInAsync(user.Id, deviceInfo, checkedPasswordHash);
    }

    public async Task<AuthResponse> GitHubLoginAsync(string code, string? deviceInfo)
    {
        var githubToken = await _gitHubOAuthService.ExchangeCodeAsync(code);
        var profile = await _gitHubOAuthService.GetUserProfileAsync(githubToken.AccessToken);

        if (string.IsNullOrEmpty(profile.Email))
        {
            throw new GitHubEmailUnavailableException();
        }

        var user = await _userRepository.GetByGitHubIdAsync(profile.GitHubId);

        if (user is null)
        {
            var existingByEmail = await _userRepository.GetByEmailAsync(profile.Email);

            // Before anything is linked, changed or mailed: a locked account must not gain a GitHub link.
            if (existingByEmail is not null && existingByEmail.Status != UserStatus.Active)
            {
                throw new AccountLockedException();
            }

            if (existingByEmail is null)
            {
                // Case 1: brand new user, created entirely from the GitHub profile.
                user = new User
                {
                    Email = profile.Email,
                    DisplayName = profile.Name ?? profile.Username,
                    AvatarUrl = profile.AvatarUrl,
                    HasPassword = false,
                    PasswordHash = null,
                    IsEmailVerified = true,
                    EmailVerifiedAt = DateTime.UtcNow,
                    GitHubId = profile.GitHubId,
                    GitHubUsername = profile.Username,
                    Role = UserRole.Developer,
                    Status = UserStatus.Active
                };
                await _userRepository.AddAsync(user);
            }
            else if (existingByEmail.IsEmailVerified)
            {
                // Case 2: a verified email/password account already owns this email — link GitHub to it.
                await EnsureGitHubCanSwitchAsync(existingByEmail, profile.GitHubId);
                existingByEmail.GitHubId = profile.GitHubId;
                existingByEmail.GitHubUsername = profile.Username;
                existingByEmail.UpdatedAt = DateTime.UtcNow;
                user = existingByEmail;

                await _emailSender.TrySendAsync(
                    user.Email,
                    "Your GitHub account has been linked",
                    $"""
                     <p>Hi {user.DisplayName},</p>
                     <p>Your ShipMate account was just linked to GitHub (@{profile.Username}).</p>
                     <p>If this wasn't you, please secure your account immediately.</p>
                     """);
            }
            else
            {
                // Case 3: the email exists but was never verified — refuse to auto-link.
                throw new EmailNotVerifiedCannotLinkException();
            }

            await _userRepository.SaveChangesAsync();
        }
        else
        {
            // Case 4: returning GitHub user — keep the cached profile fields fresh (unless the account is locked).
            if (user.Status != UserStatus.Active)
            {
                throw new AccountLockedException();
            }

            user.GitHubUsername = profile.Username;
            user.AvatarUrl = profile.AvatarUrl;
            user.UpdatedAt = DateTime.UtcNow;
        }

        await UpsertGitHubConnectionAsync(user.Id, githubToken);
        await _userRepository.SaveChangesAsync();

        return await SignInAsync(user.Id, deviceInfo);
    }

    public async Task ConnectGitHubAsync(Guid userId, string code)
    {
        var githubToken = await _gitHubOAuthService.ExchangeCodeAsync(code);
        var profile = await _gitHubOAuthService.GetUserProfileAsync(githubToken.AccessToken);

        var owner = await _userRepository.GetByGitHubIdAsync(profile.GitHubId);
        if (owner is not null && owner.Id != userId)
        {
            throw new GitHubAccountAlreadyLinkedException();
        }

        var user = await _userRepository.GetByIdAsync(userId)
            ?? throw new NotFoundException(nameof(User), userId);

        await EnsureGitHubCanSwitchAsync(user, profile.GitHubId);

        user.GitHubId = profile.GitHubId;
        user.GitHubUsername = profile.Username;
        user.AvatarUrl = profile.AvatarUrl;
        user.UpdatedAt = DateTime.UtcNow;

        await UpsertGitHubConnectionAsync(userId, githubToken);
        await _userRepository.SaveChangesAsync();

        await _emailSender.TrySendAsync(
            user.Email,
            "Your GitHub account has been linked",
            $"""
             <p>Hi {user.DisplayName},</p>
             <p>Your ShipMate account was just linked to GitHub (@{profile.Username}).</p>
             <p>If this wasn't you, please secure your account immediately.</p>
             """);
    }

    // Members hold repo access through their GitHub account: swapping it would leave the old account with push access.
    private async Task EnsureGitHubCanSwitchAsync(User user, string newGitHubId)
    {
        if (user.GitHubId is not null && user.GitHubId != newGitHubId
            && await _workspaceRepository.IsActiveMemberOfAnyWorkspaceAsync(user.Id))
        {
            throw new GitHubSwitchBlockedByLinkedWorkspacesException();
        }
    }

    public async Task DisconnectGitHubAsync(Guid userId)
    {
        var user = await _userRepository.GetByIdAsync(userId)
            ?? throw new NotFoundException(nameof(User), userId);

        if (!user.HasPassword)
        {
            throw new GitHubDisconnectRequiresPasswordException();
        }

        if (await _workspaceRepository.IsActiveMemberOfAnyWorkspaceAsync(userId))
        {
            throw new GitHubDisconnectBlockedByLinkedWorkspacesException();
        }

        user.GitHubId = null;
        user.GitHubUsername = null;
        user.UpdatedAt = DateTime.UtcNow;

        var connection = await _gitHubConnectionRepository.GetByUserIdAsync(userId);
        if (connection is not null)
        {
            _gitHubConnectionRepository.Remove(connection);
        }

        await _userRepository.SaveChangesAsync();
    }

    private async Task UpsertGitHubConnectionAsync(Guid userId, GitHubTokenResult githubToken)
    {
        var encryptedAccessToken = _encryptionService.Encrypt(githubToken.AccessToken);
        var encryptedRefreshToken = githubToken.RefreshToken is not null
            ? _encryptionService.Encrypt(githubToken.RefreshToken)
            : null;

        var connection = await _gitHubConnectionRepository.GetByUserIdAsync(userId);
        if (connection is null)
        {
            connection = new GitHubConnection
            {
                UserId = userId,
                GitHubAccessTokenEncrypted = encryptedAccessToken,
                AccessTokenExpiresAt = githubToken.ExpiresAt,
                RefreshTokenEncrypted = encryptedRefreshToken,
                RefreshTokenExpiresAt = githubToken.RefreshTokenExpiresAt,
                Scope = githubToken.Scope,
                ConnectedAt = DateTime.UtcNow
            };
            await _gitHubConnectionRepository.AddAsync(connection);
        }
        else
        {
            connection.GitHubAccessTokenEncrypted = encryptedAccessToken;
            connection.AccessTokenExpiresAt = githubToken.ExpiresAt;
            connection.RefreshTokenEncrypted = encryptedRefreshToken;
            connection.RefreshTokenExpiresAt = githubToken.RefreshTokenExpiresAt;
            connection.Scope = githubToken.Scope;
            connection.RevokedAt = null;
            _gitHubConnectionRepository.Update(connection);
        }
    }

    public async Task<AuthResponse> RefreshTokenAsync(string refreshToken)
    {
        var tokenHash = SecureTokenGenerator.Hash(refreshToken);
        var existingToken = await _refreshTokenRepository.GetByTokenHashAsync(tokenHash);

        if (existingToken is null)
        {
            throw new InvalidOrExpiredTokenException();
        }

        // Locking an account ends all its sessions first, so the token is already revoked by now.
        // Tell whoever still holds a token of the account why; nothing is issued or ended here.
        var owner = await _userRepository.GetByIdAsync(existingToken.UserId);
        if (owner is not null && owner.Status != UserStatus.Active)
        {
            throw new AccountLockedException();
        }

        if (existingToken.ExpiresAt < DateTime.UtcNow)
        {
            throw new InvalidOrExpiredTokenException();
        }

        if (existingToken.RevokedAt is not null)
        {
            // A rotated token being reused is a sign of theft: end its session, whoever holds the newest token now.
            // A token that was ended instead (logout or password change) has no newer one, so nothing else is touched.
            await _refreshTokenRepository.EndSessionAsync(existingToken.Id);
            throw new InvalidOrExpiredTokenException();
        }

        var response = await _userRepository.RunLockedAsync(existingToken.UserId, async () =>
        {
            var user = await _userRepository.GetByIdAsync(existingToken.UserId)
                ?? throw new InvalidOrExpiredTokenException();

            if (user.Status != UserStatus.Active)
            {
                throw new AccountLockedException();
            }

            var (authResponse, newRefreshToken) = CreateTokens(user, existingToken.DeviceInfo);
            return await _refreshTokenRepository.TryRotateAsync(existingToken, newRefreshToken) ? authResponse : null;
        });

        if (response is null)
        {
            // Revoked by another request since it was read: handled like any other reuse. Only now, after the
            // transaction, so each step of ending the session sees what others have just saved.
            await _refreshTokenRepository.EndSessionAsync(existingToken.Id);
            throw new InvalidOrExpiredTokenException();
        }

        return response;
    }

    public async Task LogoutAsync(string refreshToken)
    {
        var tokenHash = SecureTokenGenerator.Hash(refreshToken);
        var existingToken = await _refreshTokenRepository.GetByTokenHashAsync(tokenHash);

        // Logout is idempotent: a missing token is not an error. An already-revoked one may have just been rotated
        // by a refresh running at the same time, so the session is followed to its newest token. An expired token is
        // ignored: one leaked long ago must not be able to end today's session.
        if (existingToken is not null && existingToken.ExpiresAt > DateTime.UtcNow)
        {
            await _refreshTokenRepository.EndSessionAsync(existingToken.Id);
        }
    }

    public async Task ForgotPasswordAsync(ForgotPasswordRequest request)
    {
        var user = await _userRepository.GetByEmailAsync(request.Email);

        // Always behave the same way whether the email doesn't exist, or exists but is GitHub-only
        // (no password to reset) — this both avoids user enumeration and enforces that GitHub-only
        // accounts can't gain a password through this flow.
        // A locked or removed account gets no reset code either: same silence as for an unknown email.
        if (user is null || !user.HasPassword || user.Status != UserStatus.Active)
        {
            return;
        }

        var (code, codeHash) = SecureTokenGenerator.GenerateNumericCode();
        var resetToken = new PasswordResetToken
        {
            UserId = user.Id,
            TokenHash = codeHash,
            ExpiresAt = DateTime.UtcNow.AddMinutes(15)
        };
        await _passwordResetTokenRepository.AddAsync(resetToken);
        await _userRepository.SaveChangesAsync();

        await _emailSender.TrySendAsync(
            user.Email,
            "Reset your ShipMate password",
            $"""
             <p>Hi {user.DisplayName},</p>
             <p>Your password reset code is:</p>
             <h2>{code}</h2>
             <p>This code expires in 15 minutes. If you didn't request this, you can ignore this email.</p>
             """);
    }

    public async Task<VerifyResetCodeResponse> VerifyResetCodeAsync(VerifyResetCodeRequest request)
    {
        var user = await _userRepository.GetByEmailAsync(request.Email)
            ?? throw new InvalidOrExpiredTokenException();

        var codeHash = SecureTokenGenerator.Hash(request.Code);

        var response = await _userRepository.RunLockedAsync(user.Id, async () =>
        {
            var current = await _userRepository.GetByIdAsync(user.Id)
                ?? throw new InvalidOrExpiredTokenException();
            var resetToken = await _passwordResetTokenRepository.GetLatestAsync(current.Id);

            if (resetToken is null || resetToken.UsedAt is not null || resetToken.ExpiresAt < DateTime.UtcNow
                || !await AcceptCodeAsync(current, resetToken.TokenHash, codeHash))
            {
                return null;
            }

            // The OTP is verified but not consumed yet — issue a high-entropy session ticket instead.
            // The FE uses this ticket for the final reset-password call, so the user never re-types the code.
            var (ticketPlain, ticketHash) = SecureTokenGenerator.GenerateTokenPair();
            resetToken.VerifiedAt = DateTime.UtcNow;
            resetToken.SessionTicketHash = ticketHash;

            await _userRepository.SaveChangesAsync();

            return new VerifyResetCodeResponse { ResetTicket = ticketPlain };
        });

        return response ?? throw new InvalidOrExpiredTokenException();
    }

    public async Task ResetPasswordAsync(ResetPasswordRequest request)
    {
        var ticketHash = SecureTokenGenerator.Hash(request.ResetTicket);
        var userId = (await GetUsableTicketAsync(ticketHash)).UserId;

        // After the first check, so a made-up ticket doesn't cost a hash.
        var newPasswordHash = _passwordHasher.Hash(request.NewPassword);

        await _userRepository.RunLockedAsync(userId, async () =>
        {
            // Another request may have used the ticket, or changed the password, since the first check.
            await GetUsableTicketAsync(ticketHash);

            var user = await _userRepository.GetByIdAsync(userId)
                ?? throw new InvalidOrExpiredTokenException();

            user.PasswordHash = newPasswordHash;
            user.HasPassword = true;
            user.UpdatedAt = DateTime.UtcNow;

            // The code came from the mailbox, which is all verification asks. Also the way in for an owner whose address
            // a stranger registered first: the reset replaces the stranger's password.
            if (!user.IsEmailVerified)
            {
                user.IsEmailVerified = true;
                user.EmailVerifiedAt = DateTime.UtcNow;
                await _emailVerificationTokenRepository.InvalidateAllUnusedForUserAsync(userId);
            }

            // Changing the password is a security-sensitive event: force re-login on every device, and end this
            // ticket together with every other unused code and ticket.
            await _refreshTokenRepository.RevokeAllForUserAsync(userId);
            await _passwordResetTokenRepository.InvalidateAllUnusedForUserAsync(userId);

            return await _userRepository.SaveChangesAsync();
        });
    }

    private async Task<PasswordResetToken> GetUsableTicketAsync(string ticketHash)
    {
        var resetToken = await _passwordResetTokenRepository.GetBySessionTicketHashAsync(ticketHash);

        if (resetToken is null || resetToken.VerifiedAt is null || resetToken.UsedAt is not null || resetToken.ExpiresAt < DateTime.UtcNow)
        {
            throw new InvalidOrExpiredTokenException();
        }

        return resetToken;
    }

    // Reads the account again once it is locked: it may have been closed, or its password changed, since it was checked.
    private Task<AuthResponse> SignInAsync(Guid userId, string? deviceInfo, string? checkedPasswordHash = null) =>
        _userRepository.RunLockedAsync(userId, async () =>
        {
            var user = await _userRepository.GetByIdAsync(userId)
                ?? throw new InvalidCredentialsException();

            if (checkedPasswordHash is not null && user.PasswordHash != checkedPasswordHash)
            {
                throw new InvalidCredentialsException();
            }

            if (user.Status != UserStatus.Active)
            {
                throw new AccountLockedException();
            }

            return await StartSessionAsync(user, deviceInfo);
        });

    // Call it while the account is locked.
    private async Task<AuthResponse> StartSessionAsync(User user, string? deviceInfo)
    {
        var (response, refreshToken) = CreateTokens(user, deviceInfo);
        await _refreshTokenRepository.AddAsync(refreshToken);
        await _userRepository.SaveChangesAsync();
        return response;
    }

    private (AuthResponse Response, RefreshToken RefreshToken) CreateTokens(User user, string? deviceInfo)
    {
        var (accessToken, accessTokenExpiresAt) = _jwtTokenService.GenerateAccessToken(user);

        var (refreshTokenPlain, refreshTokenHash) = SecureTokenGenerator.GenerateTokenPair();
        var refreshTokenExpiryDays = int.Parse(_configuration["RefreshToken:ExpiryDays"] ?? "14");
        var refreshTokenExpiresAt = DateTime.UtcNow.AddDays(refreshTokenExpiryDays);

        var newRefreshToken = new RefreshToken
        {
            UserId = user.Id,
            TokenHash = refreshTokenHash,
            ExpiresAt = refreshTokenExpiresAt,
            DeviceInfo = deviceInfo
        };

        var response = new AuthResponse
        {
            AccessToken = accessToken,
            AccessTokenExpiresAt = accessTokenExpiresAt,
            RefreshToken = refreshTokenPlain,
            RefreshTokenExpiresAt = refreshTokenExpiresAt,
            User = _mapper.Map<UserDto>(user)
        };

        return (response, newRefreshToken);
    }
}
