using System.Text.RegularExpressions;
using AutoMapper;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using ShipMate.Application.DTOs.Auth;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Security;
using ShipMate.Application.Services;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;

namespace ShipMate.Tests.Application;

// Register, email OTP, login, refresh token rotation, password reset and GitHub sign-in.
public class AuthServiceTests
{
    private const string Email = "dev@example.com";
    private const string Password = "Demo@12345";

    private readonly IUserRepository _users = Substitute.For<IUserRepository>();
    private readonly IEmailVerificationTokenRepository _verificationTokens = Substitute.For<IEmailVerificationTokenRepository>();
    private readonly IPasswordResetTokenRepository _resetTokens = Substitute.For<IPasswordResetTokenRepository>();
    private readonly IRefreshTokenRepository _refreshTokens = Substitute.For<IRefreshTokenRepository>();
    private readonly IGitHubConnectionRepository _gitHubConnections = Substitute.For<IGitHubConnectionRepository>();
    private readonly IWorkspaceRepository _workspaces = Substitute.For<IWorkspaceRepository>();
    private readonly IPasswordHasher _hasher = Substitute.For<IPasswordHasher>();
    private readonly IEmailSender _emails = Substitute.For<IEmailSender>();
    private readonly IJwtTokenService _jwt = Substitute.For<IJwtTokenService>();
    private readonly IGitHubOAuthService _gitHub = Substitute.For<IGitHubOAuthService>();
    private readonly IEncryptionService _encryption = Substitute.For<IEncryptionService>();
    private readonly FakeAccountLock _lock;
    private readonly AuthService _service;

    private readonly List<RefreshToken> _issuedRefreshTokens = new();
    private readonly List<User> _addedUsers = new();
    private User? _storedByAnotherRequest;
    private string? _lastEmailBody;

    public AuthServiceTests()
    {
        _lock = new FakeAccountLock(_users);
        _lock.Runs<AuthResponse>();
        _lock.Runs<VerifyResetCodeResponse>();
        _lock.Runs<bool>();
        _users.When(u => u.AddAsync(Arg.Any<User>())).Do(call => _addedUsers.Add(call.Arg<User>()));
        _users.GetByIdAsync(Arg.Any<Guid>()).Returns(call => _addedUsers.Find(u => u.Id == call.Arg<Guid>()));

        // Slow work never runs while an account is locked.
        _hasher.Hash(Arg.Any<string>()).Returns(call =>
        {
            Assert.False(_lock.Held);
            return $"hash:{call.Arg<string>()}";
        });
        _hasher.Verify(Arg.Any<string>(), Arg.Any<string>()).Returns(call =>
        {
            Assert.False(_lock.Held);
            return call.ArgAt<string>(1) == $"hash:{call.ArgAt<string>(0)}";
        });
        _jwt.GenerateAccessToken(Arg.Any<User>()).Returns(("access-token", DateTime.UtcNow.AddMinutes(30)));
        _refreshTokens.AddAsync(Arg.Do<RefreshToken>(Issued));
        _refreshTokens.TryRotateAsync(Arg.Any<RefreshToken>(), Arg.Do<RefreshToken>(Issued)).Returns(true);
        _emails.SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Do<string>(Sent));
        _emails.TrySendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Do<string>(Sent)).Returns(true);
        _encryption.Encrypt(Arg.Any<string>()).Returns(call => $"enc:{call.Arg<string>()}");
        var configuration = Substitute.For<IConfiguration>();
        configuration["RefreshToken:ExpiryDays"].Returns("14");

        _service = new AuthService(_users, _verificationTokens, _resetTokens, _refreshTokens, _gitHubConnections,
            _workspaces, _hasher, _emails, _jwt, _gitHub, _encryption, Substitute.For<IMapper>(), configuration);
    }

    // Every token is issued while its account is locked, however the user signs in.
    private void Issued(RefreshToken token)
    {
        Assert.True(_lock.Held);
        _issuedRefreshTokens.Add(token);
    }

    private void Sent(string body)
    {
        Assert.False(_lock.Held);
        _lastEmailBody = body;
    }

    // What the service must find when it reads the account again after locking it. Another object on purpose:
    // deciding on the one read before the lock has to fail the test.
    private void AnotherRequestStored(User user, UserStatus? status = null, string? password = null) =>
        _storedByAnotherRequest = new User
        {
            Id = user.Id,
            Email = user.Email,
            HasPassword = user.HasPassword,
            PasswordHash = password is null ? user.PasswordHash : $"hash:{password}",
            IsEmailVerified = user.IsEmailVerified,
            Status = status ?? user.Status
        };

    private User ExistingUser(bool verified = true, UserStatus status = UserStatus.Active, bool hasPassword = true)
    {
        var user = new User
        {
            Email = Email,
            DisplayName = "Dev",
            PasswordHash = hasPassword ? $"hash:{Password}" : null,
            HasPassword = hasPassword,
            IsEmailVerified = verified,
            Status = status
        };
        _users.GetByEmailAsync(Email).Returns(user);
        _users.GetByIdAsync(user.Id).Returns(_ => _lock.Held ? _storedByAnotherRequest ?? user : user);
        return user;
    }

    // Each becomes the newest code of that user.
    private EmailVerificationToken VerificationCode(User user, string code)
    {
        var token = new EmailVerificationToken { UserId = user.Id, TokenHash = SecureTokenGenerator.Hash(code), ExpiresAt = DateTime.UtcNow.AddMinutes(10) };
        _verificationTokens.GetLatestAsync(user.Id).Returns(token);
        return token;
    }

    private PasswordResetToken ResetCode(User user, string code)
    {
        var token = new PasswordResetToken { UserId = user.Id, TokenHash = SecureTokenGenerator.Hash(code), ExpiresAt = DateTime.UtcNow.AddMinutes(10) };
        _resetTokens.GetLatestAsync(user.Id).Returns(token);
        return token;
    }

    // What HttpClient throws when Resend refuses the mail, and when its Timeout runs out.
    private static Exception EmailFailure(bool timesOut) =>
        timesOut ? new TaskCanceledException("timed out", new TimeoutException()) : new HttpRequestException("422");

    private string CodeInLastEmail() => Regex.Match(_lastEmailBody!, @"<h2>(\d+)</h2>").Groups[1].Value;

    // ---------- Register and email verification ----------

    [Fact]
    public async Task Register_CreatesAnUnverifiedDeveloper_AndEmailsACodeThatMatchesTheStoredHash()
    {
        User? created = null;
        EmailVerificationToken? token = null;
        _users.AddAsync(Arg.Do<User>(u => created = u));
        _verificationTokens.AddAsync(Arg.Do<EmailVerificationToken>(t => token = t));

        await _service.RegisterAsync(new RegisterRequest { Email = Email, Password = Password, DisplayName = "Dev" });

        Assert.NotNull(created);
        Assert.False(created.IsEmailVerified);
        Assert.Equal(UserRole.Developer, created.Role);
        Assert.Equal($"hash:{Password}", created.PasswordHash);
        Assert.NotNull(token);
        Assert.Equal(created.Id, token.UserId);
        Assert.Equal(SecureTokenGenerator.Hash(CodeInLastEmail()), token.TokenHash);
        Assert.InRange(token.ExpiresAt, DateTime.UtcNow.AddMinutes(14), DateTime.UtcNow.AddMinutes(16));
        await _emails.Received(1).SendAsync(Email, Arg.Any<string>(), Arg.Any<string>());
    }

    // Resend refuses an address (422), is down, or times out: the account and its code are already saved.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Register_WhenTheVerificationEmailCannotBeSent_KeepsTheAccountAndSaysSo(bool timesOut)
    {
        _emails.SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()).Returns(Task.FromException(EmailFailure(timesOut)));

        await Assert.ThrowsAsync<EmailDeliveryFailedException>(() =>
            _service.RegisterAsync(new RegisterRequest { Email = Email, Password = Password, DisplayName = "Dev" }));

        await _users.Received(1).AddAsync(Arg.Is<User>(u => u.Email == Email));
        await _users.Received(1).SaveChangesAsync();
    }

    [Fact]
    public async Task Register_EmailAlreadyUsed_IsRejectedAndNoEmailIsSent()
    {
        ExistingUser();

        await Assert.ThrowsAsync<EmailAlreadyExistsException>(() =>
            _service.RegisterAsync(new RegisterRequest { Email = Email, Password = Password, DisplayName = "Dev" }));

        await _users.DidNotReceive().AddAsync(Arg.Any<User>());
        await _emails.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task VerifyEmail_RightCode_VerifiesTheUserUsesTheCodeAndSignsIn()
    {
        var user = ExistingUser(verified: false);
        var token = VerificationCode(user, "123456");

        var response = await _service.VerifyEmailAsync(new VerifyEmailRequest { Email = Email, Code = "123456" });

        Assert.True(user.IsEmailVerified);
        Assert.NotNull(token.UsedAt);
        Assert.Equal("access-token", response.AccessToken);
        var refresh = Assert.Single(_issuedRefreshTokens);
        Assert.Equal(SecureTokenGenerator.Hash(response.RefreshToken), refresh.TokenHash);
    }

    public static TheoryData<string> BadCodes => new() { "wrong", "expired", "used", "unknown-email" };

    [Theory]
    [MemberData(nameof(BadCodes))]
    public async Task VerifyEmail_WrongExpiredUsedOrUnknown_IsRejected(string scenario)
    {
        var user = ExistingUser(verified: false);
        var token = VerificationCode(user, scenario == "wrong" ? "654321" : "123456");
        if (scenario == "expired") token.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        if (scenario == "used") token.UsedAt = DateTime.UtcNow.AddMinutes(-1);

        var email = scenario == "unknown-email" ? "nobody@example.com" : Email;
        await Assert.ThrowsAsync<InvalidOrExpiredTokenException>(() =>
            _service.VerifyEmailAsync(new VerifyEmailRequest { Email = email, Code = "123456" }));

        Assert.False(user.IsEmailVerified);
        Assert.Empty(_issuedRefreshTokens);
    }

    [Fact]
    public async Task ResendVerification_UnverifiedUser_InvalidatesOldCodesAndSendsANewOne()
    {
        var user = ExistingUser(verified: false);

        await _service.ResendVerificationAsync(new ResendVerificationRequest { Email = Email });

        await _verificationTokens.Received(1).InvalidateAllUnusedForUserAsync(user.Id);
        await _verificationTokens.Received(1).AddAsync(Arg.Is<EmailVerificationToken>(t =>
            t.TokenHash == SecureTokenGenerator.Hash(CodeInLastEmail())));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResendVerification_WhenTheEmailCannotBeSent_SaysSo(bool timesOut)
    {
        ExistingUser(verified: false);
        _emails.SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()).Returns(Task.FromException(EmailFailure(timesOut)));

        await Assert.ThrowsAsync<EmailDeliveryFailedException>(() =>
            _service.ResendVerificationAsync(new ResendVerificationRequest { Email = Email }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResendVerification_UnknownOrVerifiedEmail_DoesNothingSilently(bool accountExists)
    {
        if (accountExists) ExistingUser(verified: true);

        await _service.ResendVerificationAsync(new ResendVerificationRequest { Email = Email });

        await _emails.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
        await _verificationTokens.DidNotReceive().AddAsync(Arg.Any<EmailVerificationToken>());
    }

    // ---------- Login ----------

    [Fact]
    public async Task Login_RightPassword_IssuesTokensForThatDevice()
    {
        ExistingUser();

        var response = await _service.LoginAsync(new LoginRequest { Email = Email, Password = Password }, "Chrome");

        Assert.Equal("access-token", response.AccessToken);
        Assert.Equal("Chrome", Assert.Single(_issuedRefreshTokens).DeviceInfo);
    }

    [Fact]
    public async Task Login_WrongPasswordAndUnknownEmail_GiveTheSameError()
    {
        ExistingUser();

        await Assert.ThrowsAsync<InvalidCredentialsException>(() =>
            _service.LoginAsync(new LoginRequest { Email = Email, Password = "Sai@12345" }, null));
        await Assert.ThrowsAsync<InvalidCredentialsException>(() =>
            _service.LoginAsync(new LoginRequest { Email = "nobody@example.com", Password = Password }, null));
        Assert.Empty(_issuedRefreshTokens);
    }

    [Fact]
    public async Task Login_GitHubOnlyAccountWithoutPassword_IsRejected()
    {
        ExistingUser(hasPassword: false);

        await Assert.ThrowsAsync<InvalidCredentialsException>(() =>
            _service.LoginAsync(new LoginRequest { Email = Email, Password = Password }, null));
    }

    [Fact]
    public async Task Login_LockedAccount_IsRejected()
    {
        ExistingUser(status: UserStatus.Locked);

        await Assert.ThrowsAsync<AccountLockedException>(() =>
            _service.LoginAsync(new LoginRequest { Email = Email, Password = Password }, null));
    }

    [Fact]
    public async Task Login_EmailNotVerified_IsRejected()
    {
        ExistingUser(verified: false);

        await Assert.ThrowsAsync<EmailNotVerifiedException>(() =>
            _service.LoginAsync(new LoginRequest { Email = Email, Password = Password }, null));
    }

    // ---------- Refresh token and logout ----------

    private RefreshToken StoredRefreshToken(User user, string plain, DateTime? expiresAt = null, DateTime? revokedAt = null)
    {
        var token = new RefreshToken
        {
            UserId = user.Id,
            TokenHash = SecureTokenGenerator.Hash(plain),
            ExpiresAt = expiresAt ?? DateTime.UtcNow.AddDays(1),
            RevokedAt = revokedAt,
            DeviceInfo = "Chrome"
        };
        _refreshTokens.GetByTokenHashAsync(token.TokenHash).Returns(token);
        return token;
    }

    [Fact]
    public async Task Refresh_ValidToken_IsRotated()
    {
        var user = ExistingUser();
        var old = StoredRefreshToken(user, "old-token");

        var response = await _service.RefreshTokenAsync("old-token");

        var issued = Assert.Single(_issuedRefreshTokens);
        await _refreshTokens.Received(1).TryRotateAsync(old, issued);
        await _refreshTokens.DidNotReceive().AddAsync(Arg.Any<RefreshToken>());
        await _refreshTokens.DidNotReceive().EndSessionAsync(Arg.Any<Guid>());
        Assert.Equal(SecureTokenGenerator.Hash(response.RefreshToken), issued.TokenHash);
        Assert.Equal("Chrome", issued.DeviceInfo);
        Assert.NotEqual("old-token", response.RefreshToken);
    }

    [Fact]
    public async Task Refresh_UnknownOrExpiredToken_IsRejected()
    {
        var user = ExistingUser();
        StoredRefreshToken(user, "expired", expiresAt: DateTime.UtcNow.AddMinutes(-1));

        await Assert.ThrowsAsync<InvalidOrExpiredTokenException>(() => _service.RefreshTokenAsync("expired"));
        await Assert.ThrowsAsync<InvalidOrExpiredTokenException>(() => _service.RefreshTokenAsync("never-issued"));
        Assert.Empty(_issuedRefreshTokens);
    }

    [Fact]
    public async Task Refresh_ReusingARevokedToken_EndsThatSessionOnly()
    {
        var user = ExistingUser();
        var stolen = StoredRefreshToken(user, "stolen", revokedAt: DateTime.UtcNow.AddMinutes(-5));

        await Assert.ThrowsAsync<InvalidOrExpiredTokenException>(() => _service.RefreshTokenAsync("stolen"));

        await _refreshTokens.Received(1).EndSessionAsync(stolen.Id);
        await _refreshTokens.DidNotReceive().RevokeAllForUserAsync(Arg.Any<Guid>());
        Assert.Empty(_issuedRefreshTokens);
    }

    // Both requests read the token while it was still valid, and the other one rotated or ended it first.
    [Fact]
    public async Task Refresh_WhenAnotherRequestRevokedTheTokenFirst_EndsThatSessionOnly()
    {
        var user = ExistingUser();
        var shared = StoredRefreshToken(user, "shared");
        _refreshTokens.TryRotateAsync(Arg.Any<RefreshToken>(), Arg.Any<RefreshToken>()).Returns(false);
        // Each step of ending a session must see what others have just saved, so it stays out of the transaction.
        _refreshTokens.When(r => r.EndSessionAsync(Arg.Any<Guid>())).Do(_ => Assert.False(_lock.Held));

        await Assert.ThrowsAsync<InvalidOrExpiredTokenException>(() => _service.RefreshTokenAsync("shared"));

        await _refreshTokens.Received(1).EndSessionAsync(shared.Id);
        await _refreshTokens.DidNotReceive().RevokeAllForUserAsync(Arg.Any<Guid>());
        await _refreshTokens.DidNotReceive().AddAsync(Arg.Any<RefreshToken>());
        await _users.DidNotReceive().SaveChangesAsync();
    }

    [Fact]
    public async Task Logout_EndsTheSession_EvenWhenItsTokenWasJustRotated()
    {
        var user = ExistingUser();
        var current = StoredRefreshToken(user, "session");
        var rotated = StoredRefreshToken(user, "rotated", revokedAt: DateTime.UtcNow);

        await _service.LogoutAsync("session");
        await _service.LogoutAsync("rotated");
        await _service.LogoutAsync("never-issued");

        await _refreshTokens.Received(1).EndSessionAsync(current.Id);
        await _refreshTokens.Received(1).EndSessionAsync(rotated.Id);
        await _refreshTokens.ReceivedWithAnyArgs(2).EndSessionAsync(default);
    }

    // A token leaked long ago must not be able to end today's session, whether or not it was rotated.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Logout_WithAnExpiredToken_LeavesTheSessionAlone(bool rotated)
    {
        var user = ExistingUser();
        var expired = StoredRefreshToken(user, "expired", expiresAt: DateTime.UtcNow.AddMinutes(-1),
            revokedAt: rotated ? DateTime.UtcNow.AddDays(-14) : null);
        var revokedAt = expired.RevokedAt;

        await _service.LogoutAsync("expired");

        await _refreshTokens.DidNotReceive().EndSessionAsync(Arg.Any<Guid>());
        Assert.Equal(revokedAt, expired.RevokedAt);
    }

    // ---------- Password reset ----------

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task ForgotPassword_UnknownOrGitHubOnlyAccount_DoesNothingSilently(bool accountExists, bool hasPassword)
    {
        if (accountExists) ExistingUser(hasPassword: hasPassword);

        await _service.ForgotPasswordAsync(new ForgotPasswordRequest { Email = Email });

        await _resetTokens.DidNotReceive().AddAsync(Arg.Any<PasswordResetToken>());
        await _emails.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task ForgotPassword_ExistingAccount_EmailsACodeThatMatchesTheStoredHash()
    {
        ExistingUser();

        await _service.ForgotPasswordAsync(new ForgotPasswordRequest { Email = Email });

        await _resetTokens.Received(1).AddAsync(Arg.Is<PasswordResetToken>(t =>
            t.TokenHash == SecureTokenGenerator.Hash(CodeInLastEmail())));
    }

    // A visible failure would tell a stranger that this email has an account.
    [Fact]
    public async Task ForgotPassword_WhenTheEmailCannotBeSent_StaysSilentLikeAnUnknownAccount()
    {
        ExistingUser();
        _emails.TrySendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()).Returns(false);

        await _service.ForgotPasswordAsync(new ForgotPasswordRequest { Email = Email });
    }

    [Fact]
    public async Task VerifyResetCode_RightCode_ReturnsATicketWithoutUsingTheCode()
    {
        var user = ExistingUser();
        var token = ResetCode(user, "654321");

        var response = await _service.VerifyResetCodeAsync(new VerifyResetCodeRequest { Email = Email, Code = "654321" });

        Assert.NotNull(token.VerifiedAt);
        Assert.Null(token.UsedAt);
        Assert.Equal(SecureTokenGenerator.Hash(response.ResetTicket), token.SessionTicketHash);
    }

    [Fact]
    public async Task VerifyResetCode_WrongCode_IsRejected()
    {
        ExistingUser();

        await Assert.ThrowsAsync<InvalidOrExpiredTokenException>(() =>
            _service.VerifyResetCodeAsync(new VerifyResetCodeRequest { Email = Email, Code = "000000" }));
    }

    [Fact]
    public async Task ResetPassword_VerifiedTicket_ChangesThePasswordAndEndsEverySession()
    {
        var user = ExistingUser();
        var token = new PasswordResetToken { UserId = user.Id, ExpiresAt = DateTime.UtcNow.AddMinutes(10), VerifiedAt = DateTime.UtcNow };
        _resetTokens.GetBySessionTicketHashAsync(SecureTokenGenerator.Hash("ticket")).Returns(token);
        var endedWhileLocked = new List<bool>();
        _refreshTokens.When(r => r.RevokeAllForUserAsync(user.Id)).Do(_ => endedWhileLocked.Add(_lock.Held));
        _resetTokens.When(r => r.InvalidateAllUnusedForUserAsync(user.Id)).Do(_ => endedWhileLocked.Add(_lock.Held));

        await _service.ResetPasswordAsync(new ResetPasswordRequest { ResetTicket = "ticket", NewPassword = "Moi@12345" });

        Assert.Equal("hash:Moi@12345", user.PasswordHash);
        Assert.Equal([true, true], endedWhileLocked);
    }

    // The way in for an owner whose address a stranger registered and never verified.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResetPassword_VerifiesAnEmailThatWasNot(bool alreadyVerified)
    {
        var user = ExistingUser(verified: alreadyVerified);
        var verifiedAt = DateTime.UtcNow.AddDays(-30);
        user.EmailVerifiedAt = alreadyVerified ? verifiedAt : null;
        _resetTokens.GetBySessionTicketHashAsync(SecureTokenGenerator.Hash("ticket")).Returns(
            new PasswordResetToken { UserId = user.Id, ExpiresAt = DateTime.UtcNow.AddMinutes(10), VerifiedAt = DateTime.UtcNow });

        await _service.ResetPasswordAsync(new ResetPasswordRequest { ResetTicket = "ticket", NewPassword = "Moi@12345" });

        Assert.True(user.IsEmailVerified);
        if (alreadyVerified)
        {
            Assert.Equal(verifiedAt, user.EmailVerifiedAt);
        }
        else
        {
            Assert.NotNull(user.EmailVerifiedAt);
            await _verificationTokens.Received(1).InvalidateAllUnusedForUserAsync(user.Id);
        }
    }

    // Both requests found the ticket unused, and the other one changed the password first.
    [Fact]
    public async Task ResetPassword_WhenAnotherRequestUsedTheTicketFirst_IsRejected()
    {
        var user = ExistingUser();
        PasswordResetToken Ticket(DateTime? usedAt) =>
            new() { UserId = user.Id, ExpiresAt = DateTime.UtcNow.AddMinutes(10), VerifiedAt = DateTime.UtcNow, UsedAt = usedAt };
        _resetTokens.GetBySessionTicketHashAsync(SecureTokenGenerator.Hash("ticket"))
            .Returns(_ => Ticket(_lock.Held ? DateTime.UtcNow : null));

        await Assert.ThrowsAsync<InvalidOrExpiredTokenException>(() =>
            _service.ResetPasswordAsync(new ResetPasswordRequest { ResetTicket = "ticket", NewPassword = "Moi@12345" }));

        Assert.Equal($"hash:{Password}", user.PasswordHash);
        await _refreshTokens.DidNotReceive().RevokeAllForUserAsync(Arg.Any<Guid>());
    }

    [Fact]
    public async Task ResetPassword_UnknownTicket_IsRejectedWithoutHashingThePassword()
    {
        await Assert.ThrowsAsync<InvalidOrExpiredTokenException>(() =>
            _service.ResetPasswordAsync(new ResetPasswordRequest { ResetTicket = "made-up", NewPassword = "Moi@12345" }));

        _hasher.DidNotReceive().Hash(Arg.Any<string>());
    }

    [Theory]
    [InlineData("not-verified")]
    [InlineData("used")]
    [InlineData("expired")]
    public async Task ResetPassword_TicketNotUsable_IsRejected(string scenario)
    {
        var user = ExistingUser();
        var token = new PasswordResetToken
        {
            UserId = user.Id,
            ExpiresAt = scenario == "expired" ? DateTime.UtcNow.AddMinutes(-1) : DateTime.UtcNow.AddMinutes(10),
            VerifiedAt = scenario == "not-verified" ? null : DateTime.UtcNow,
            UsedAt = scenario == "used" ? DateTime.UtcNow : null
        };
        _resetTokens.GetBySessionTicketHashAsync(SecureTokenGenerator.Hash("ticket")).Returns(token);

        await Assert.ThrowsAsync<InvalidOrExpiredTokenException>(() =>
            _service.ResetPasswordAsync(new ResetPasswordRequest { ResetTicket = "ticket", NewPassword = "Moi@12345" }));

        Assert.Equal($"hash:{Password}", user.PasswordHash);
    }

    // ---------- GitHub sign-in, connect and disconnect ----------

    private void GitHubReturns(string? email, string gitHubId = "gh-1")
    {
        _gitHub.ExchangeCodeAsync("code").Returns(new GitHubTokenResult { AccessToken = "gh-token", Scope = "repo" });
        _gitHub.GetUserProfileAsync("gh-token").Returns(new GitHubProfileResult
        {
            GitHubId = gitHubId, Username = "dev-gh", Email = email, Name = "Dev GH"
        });
    }

    [Fact]
    public async Task GitHubLogin_NewEmail_CreatesAVerifiedAccountWithoutPassword_AndStoresTheEncryptedToken()
    {
        GitHubReturns("new@example.com");
        User? created = null;
        _users.AddAsync(Arg.Do<User>(u => created = u));

        await _service.GitHubLoginAsync("code", null);

        Assert.NotNull(created);
        Assert.True(created.IsEmailVerified);
        Assert.False(created.HasPassword);
        Assert.Equal("dev-gh", created.GitHubUsername);
        await _gitHubConnections.Received(1).AddAsync(Arg.Is<GitHubConnection>(c =>
            c.UserId == created.Id && c.GitHubAccessTokenEncrypted == "enc:gh-token"));
    }

    [Fact]
    public async Task GitHubLogin_VerifiedAccountWithThatEmail_IsLinkedAndTheOwnerIsWarned()
    {
        var user = ExistingUser();
        GitHubReturns(Email);

        await _service.GitHubLoginAsync("code", null);

        Assert.Equal("gh-1", user.GitHubId);
        await _users.DidNotReceive().AddAsync(Arg.Any<User>());
        await _emails.Received(1).TrySendAsync(Email, "Your GitHub account has been linked", Arg.Any<string>());
    }

    [Fact]
    public async Task GitHubLogin_UnverifiedAccountWithThatEmail_IsNotLinked()
    {
        var user = ExistingUser(verified: false);
        GitHubReturns(Email);

        await Assert.ThrowsAsync<EmailNotVerifiedCannotLinkException>(() => _service.GitHubLoginAsync("code", null));

        Assert.Null(user.GitHubId);
        Assert.Empty(_issuedRefreshTokens);
    }

    [Fact]
    public async Task GitHubLogin_NoPublicEmail_IsRejected()
    {
        GitHubReturns(email: null);

        await Assert.ThrowsAsync<GitHubEmailUnavailableException>(() => _service.GitHubLoginAsync("code", null));
    }

    [Fact]
    public async Task ConnectGitHub_AccountAlreadyLinkedToSomeoneElse_IsRejected()
    {
        var user = ExistingUser();
        GitHubReturns(Email);
        _users.GetByGitHubIdAsync("gh-1").Returns(new User { Email = "other@example.com" });

        await Assert.ThrowsAsync<GitHubAccountAlreadyLinkedException>(() => _service.ConnectGitHubAsync(user.Id, "code"));

        Assert.Null(user.GitHubId);
    }

    [Fact]
    public async Task ConnectGitHub_AnotherAccountWhileInAWorkspace_IsRejectedAndKeepsTheOldOne()
    {
        var user = ExistingUser();
        user.GitHubId = "gh-old";
        GitHubReturns(Email);
        _workspaces.IsActiveMemberOfAnyWorkspaceAsync(user.Id).Returns(true);

        await Assert.ThrowsAsync<GitHubSwitchBlockedByLinkedWorkspacesException>(() => _service.ConnectGitHubAsync(user.Id, "code"));

        Assert.Equal("gh-old", user.GitHubId);
    }

    [Fact]
    public async Task ConnectGitHub_AnotherAccountWithoutAnyWorkspace_IsAllowed()
    {
        var user = ExistingUser();
        user.GitHubId = "gh-old";
        GitHubReturns(Email);

        await _service.ConnectGitHubAsync(user.Id, "code");

        Assert.Equal("gh-1", user.GitHubId);
    }

    [Fact]
    public async Task GitHubLogin_AnotherAccountOnAVerifiedEmailInAWorkspace_IsRejectedAndKeepsTheOldOne()
    {
        var user = ExistingUser();
        user.GitHubId = "gh-old";
        GitHubReturns(Email);
        _workspaces.IsActiveMemberOfAnyWorkspaceAsync(user.Id).Returns(true);

        await Assert.ThrowsAsync<GitHubSwitchBlockedByLinkedWorkspacesException>(() => _service.GitHubLoginAsync("code", null));

        Assert.Equal("gh-old", user.GitHubId);
        Assert.Empty(_issuedRefreshTokens);
    }

    [Fact]
    public async Task DisconnectGitHub_AccountWithoutPassword_IsRejected()
    {
        var user = ExistingUser(hasPassword: false);
        user.GitHubId = "gh-1";

        await Assert.ThrowsAsync<GitHubDisconnectRequiresPasswordException>(() => _service.DisconnectGitHubAsync(user.Id));

        Assert.Equal("gh-1", user.GitHubId);
    }

    [Fact]
    public async Task DisconnectGitHub_ManagerOfAWorkspaceWithALinkedRepo_IsRejected()
    {
        var user = ExistingUser();
        user.GitHubId = "gh-1";
        _workspaces.IsActiveMemberOfAnyWorkspaceAsync(user.Id).Returns(true);

        await Assert.ThrowsAsync<GitHubDisconnectBlockedByLinkedWorkspacesException>(() => _service.DisconnectGitHubAsync(user.Id));

        Assert.Equal("gh-1", user.GitHubId);
    }

    [Fact]
    public async Task DisconnectGitHub_ClearsTheLinkAndRemovesTheStoredToken()
    {
        var user = ExistingUser();
        user.GitHubId = "gh-1";
        user.GitHubUsername = "dev-gh";
        var connection = new GitHubConnection { UserId = user.Id };
        _gitHubConnections.GetByUserIdAsync(user.Id).Returns(connection);

        await _service.DisconnectGitHubAsync(user.Id);

        Assert.Null(user.GitHubId);
        Assert.Null(user.GitHubUsername);
        _gitHubConnections.Received(1).Remove(connection);
    }

    // ---------- A locked or removed account (nothing is issued, linked or sent) ----------

    public static TheoryData<UserStatus> ClosedStatuses => new() { UserStatus.Locked, UserStatus.Removed };

    [Theory]
    [MemberData(nameof(ClosedStatuses))]
    public async Task Login_ClosedAccount_WrongPasswordStillLooksLikeAnyWrongPassword(UserStatus status)
    {
        ExistingUser(status: status);

        await Assert.ThrowsAsync<InvalidCredentialsException>(() =>
            _service.LoginAsync(new LoginRequest { Email = Email, Password = "Sai@12345" }, null));
    }

    [Fact]
    public async Task Login_UnverifiedAndLocked_WrongPasswordDoesNotTellEither()
    {
        ExistingUser(verified: false, status: UserStatus.Locked);

        await Assert.ThrowsAsync<InvalidCredentialsException>(() =>
            _service.LoginAsync(new LoginRequest { Email = Email, Password = "Sai@12345" }, null));
    }

    [Theory]
    [MemberData(nameof(ClosedStatuses))]
    public async Task Refresh_ClosedAccount_IsRefusedAndTheTokenIsNotRotated(UserStatus status)
    {
        var user = ExistingUser(status: status);
        var token = StoredRefreshToken(user, "refresh-1");

        await Assert.ThrowsAsync<AccountLockedException>(() => _service.RefreshTokenAsync("refresh-1"));

        Assert.Null(token.RevokedAt);
        Assert.Empty(_issuedRefreshTokens);
    }

    // Locking ends every session first, so the next refresh carries a revoked token (BUG-24).
    [Theory]
    [MemberData(nameof(ClosedStatuses))]
    public async Task Refresh_RevokedTokenOfClosedAccount_SaysTheAccountIsClosed(UserStatus status)
    {
        var user = ExistingUser(status: status);
        StoredRefreshToken(user, "refresh-1", revokedAt: DateTime.UtcNow.AddMinutes(-1));

        await Assert.ThrowsAsync<AccountLockedException>(() => _service.RefreshTokenAsync("refresh-1"));

        await _refreshTokens.DidNotReceive().EndSessionAsync(Arg.Any<Guid>());
        Assert.Empty(_issuedRefreshTokens);
    }

    [Fact]
    public async Task Refresh_ExpiredTokenOfClosedAccount_SaysTheAccountIsClosed()
    {
        var user = ExistingUser(status: UserStatus.Locked);
        StoredRefreshToken(user, "expired", expiresAt: DateTime.UtcNow.AddMinutes(-1));

        await Assert.ThrowsAsync<AccountLockedException>(() => _service.RefreshTokenAsync("expired"));

        Assert.Empty(_issuedRefreshTokens);
    }

    [Fact]
    public async Task Refresh_UnknownToken_DoesNotReadAnyAccount()
    {
        ExistingUser(status: UserStatus.Locked);

        await Assert.ThrowsAsync<InvalidOrExpiredTokenException>(() => _service.RefreshTokenAsync("never-issued"));

        await _users.DidNotReceive().GetByIdAsync(Arg.Any<Guid>());
    }

    [Fact]
    public async Task VerifyEmail_RightCodeButLockedAccount_IssuesNothing()
    {
        var user = ExistingUser(verified: false, status: UserStatus.Locked);
        var token = VerificationCode(user, "123456");

        await Assert.ThrowsAsync<AccountLockedException>(() =>
            _service.VerifyEmailAsync(new VerifyEmailRequest { Email = Email, Code = "123456" }));

        Assert.False(user.IsEmailVerified);
        Assert.Null(token.UsedAt);
        Assert.Empty(_issuedRefreshTokens);
        await _users.DidNotReceive().SaveChangesAsync();
    }

    // ---------- Limit on wrong codes (email verification and password reset share one counter) ----------

    private Task EnterCodeAsync(bool reset, string code) => reset
        ? _service.VerifyResetCodeAsync(new VerifyResetCodeRequest { Email = Email, Code = code })
        : _service.VerifyEmailAsync(new VerifyEmailRequest { Email = Email, Code = code });

    private async Task EnterWrongCodesAsync(bool reset, int times)
    {
        for (var i = 0; i < times; i++)
        {
            await Assert.ThrowsAsync<InvalidOrExpiredTokenException>(() => EnterCodeAsync(reset, "000000"));
        }
    }

    private User UserWithBothCodes(int failedAttempts = 0, DateTime? windowEndsAt = null)
    {
        var user = ExistingUser(verified: false);
        user.OtpFailedAttempts = failedAttempts;
        user.OtpWindowEndsAt = windowEndsAt;
        VerificationCode(user, "123456");
        ResetCode(user, "123456");
        return user;
    }

    // An exception inside the locked work would undo the count, and the limit would never be reached.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WrongCode_IsCountedAndKept(bool reset)
    {
        var user = UserWithBothCodes();
        var savedWhileLocked = new List<bool>();
        _users.When(u => u.SaveChangesAsync()).Do(_ => savedWhileLocked.Add(_lock.Held));

        await EnterWrongCodesAsync(reset, times: 1);

        Assert.Equal(1, user.OtpFailedAttempts);
        Assert.InRange(user.OtpWindowEndsAt!.Value, DateTime.UtcNow.AddMinutes(59), DateTime.UtcNow.AddMinutes(61));
        Assert.Equal([true], savedWhileLocked);
        Assert.False(_lock.RolledBack);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RightCode_AfterFiveWrongOnes_IsRefusedAndChangesNothing(bool reset)
    {
        var user = UserWithBothCodes();
        await EnterWrongCodesAsync(reset, times: 5);
        var windowEndsAt = user.OtpWindowEndsAt;

        await Assert.ThrowsAsync<InvalidOrExpiredTokenException>(() => EnterCodeAsync(reset, "123456"));
        await EnterWrongCodesAsync(reset, times: 1);

        Assert.Equal(5, user.OtpFailedAttempts);
        Assert.Equal(windowEndsAt, user.OtpWindowEndsAt);
        Assert.False(user.IsEmailVerified);
        Assert.Empty(_issuedRefreshTokens);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WrongCodes_OfBothKinds_AreCountedTogether(bool lastIsReset)
    {
        UserWithBothCodes();
        await EnterWrongCodesAsync(!lastIsReset, times: 3);
        await EnterWrongCodesAsync(lastIsReset, times: 2);

        await Assert.ThrowsAsync<InvalidOrExpiredTokenException>(() => EnterCodeAsync(!lastIsReset, "123456"));
    }

    // Four wrong codes in a window that is still open, or a full count in one that has ended.
    [Theory]
    [InlineData(false, 4, 10)]
    [InlineData(true, 4, 10)]
    [InlineData(false, 5, -1)]
    [InlineData(true, 5, -1)]
    public async Task RightCode_WhenNotBlocked_IsAcceptedAndStartsTheCountAgain(bool reset, int failedAttempts, int minutesUntilTheEnd)
    {
        var user = UserWithBothCodes(failedAttempts, DateTime.UtcNow.AddMinutes(minutesUntilTheEnd));

        await EnterCodeAsync(reset, "123456");

        Assert.Equal(0, user.OtpFailedAttempts);
        Assert.Null(user.OtpWindowEndsAt);
    }

    // Nothing can be guessed, so a stranger can't use this to block someone who never asked for a code.
    [Theory]
    [InlineData(false, "none")]
    [InlineData(false, "expired")]
    [InlineData(false, "used")]
    [InlineData(true, "none")]
    [InlineData(true, "expired")]
    [InlineData(true, "used")]
    public async Task WrongCode_WithoutAUsableCode_IsNotCounted(bool reset, string newestCode)
    {
        var user = ExistingUser(verified: false);
        if (newestCode != "none")
        {
            DateTime? usedAt = newestCode == "used" ? DateTime.UtcNow : null;
            var expiresAt = DateTime.UtcNow.AddMinutes(newestCode == "expired" ? -1 : 10);
            var verification = VerificationCode(user, "123456");
            (verification.UsedAt, verification.ExpiresAt) = (usedAt, expiresAt);
            var resetCode = ResetCode(user, "123456");
            (resetCode.UsedAt, resetCode.ExpiresAt) = (usedAt, expiresAt);
        }

        await EnterWrongCodesAsync(reset, times: 6);

        Assert.Equal(0, user.OtpFailedAttempts);
        Assert.Null(user.OtpWindowEndsAt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANewCode_DoesNotLiftTheBlock(bool reset)
    {
        var windowEndsAt = DateTime.UtcNow.AddMinutes(30);
        var user = UserWithBothCodes(failedAttempts: 5, windowEndsAt);

        if (reset) await _service.ForgotPasswordAsync(new ForgotPasswordRequest { Email = Email });
        else await _service.ResendVerificationAsync(new ResendVerificationRequest { Email = Email });
        var newCode = CodeInLastEmail();
        VerificationCode(user, newCode);
        ResetCode(user, newCode);

        await Assert.ThrowsAsync<InvalidOrExpiredTokenException>(() => EnterCodeAsync(reset, newCode));
        Assert.Equal(5, user.OtpFailedAttempts);
        Assert.Equal(windowEndsAt, user.OtpWindowEndsAt);
    }

    // The count is read after the lock too: many requests at once must not all see the old one.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RightCode_WhenOthersReachedTheLimitMeanwhile_IsRefused(bool reset)
    {
        var user = UserWithBothCodes();
        AnotherRequestStored(user);
        _storedByAnotherRequest!.OtpFailedAttempts = 5;
        _storedByAnotherRequest.OtpWindowEndsAt = DateTime.UtcNow.AddMinutes(30);

        await Assert.ThrowsAsync<InvalidOrExpiredTokenException>(() => EnterCodeAsync(reset, "123456"));
        Assert.Empty(_issuedRefreshTokens);
    }

    // ---------- The account changed after it was checked, before the token was issued ----------

    [Fact]
    public async Task Login_WhenThePasswordChangedMeanwhile_IsRejected()
    {
        AnotherRequestStored(ExistingUser(), password: "Moi@12345");

        await Assert.ThrowsAsync<InvalidCredentialsException>(() =>
            _service.LoginAsync(new LoginRequest { Email = Email, Password = Password }, null));

        Assert.Empty(_issuedRefreshTokens);
    }

    [Theory]
    [MemberData(nameof(ClosedStatuses))]
    public async Task Login_WhenTheAccountWasClosedMeanwhile_IsRejected(UserStatus status)
    {
        AnotherRequestStored(ExistingUser(), status);

        await Assert.ThrowsAsync<AccountLockedException>(() =>
            _service.LoginAsync(new LoginRequest { Email = Email, Password = Password }, null));

        Assert.Empty(_issuedRefreshTokens);
    }

    [Fact]
    public async Task Refresh_WhenTheAccountWasClosedMeanwhile_IsRejected()
    {
        var user = ExistingUser();
        StoredRefreshToken(user, "refresh-1");
        AnotherRequestStored(user, UserStatus.Locked);

        await Assert.ThrowsAsync<AccountLockedException>(() => _service.RefreshTokenAsync("refresh-1"));

        Assert.Empty(_issuedRefreshTokens);
    }

    [Fact]
    public async Task GitHubLogin_WhenTheAccountWasClosedMeanwhile_IsRejected()
    {
        var user = ExistingUser();
        user.GitHubId = "gh-1";
        _users.GetByGitHubIdAsync("gh-1").Returns(user);
        GitHubReturns(Email);
        AnotherRequestStored(user, UserStatus.Locked);

        await Assert.ThrowsAsync<AccountLockedException>(() => _service.GitHubLoginAsync("code", null));

        Assert.Empty(_issuedRefreshTokens);
    }

    [Fact]
    public async Task VerifyEmail_WhenTheAccountWasClosedMeanwhile_IssuesNothing()
    {
        var user = ExistingUser(verified: false);
        var token = VerificationCode(user, "123456");
        AnotherRequestStored(user, UserStatus.Locked);

        await Assert.ThrowsAsync<AccountLockedException>(() =>
            _service.VerifyEmailAsync(new VerifyEmailRequest { Email = Email, Code = "123456" }));

        Assert.False(_storedByAnotherRequest!.IsEmailVerified);
        Assert.Null(token.UsedAt);
        Assert.Empty(_issuedRefreshTokens);
    }

    // A password change ends every unused code, so a ticket must not be created from one at the same moment.
    [Fact]
    public async Task VerifyResetCode_ReadsTheCodeWhileTheAccountIsLocked()
    {
        var user = ExistingUser();
        var token = ResetCode(user, "654321");
        var readWhileLocked = new List<bool>();
        _resetTokens.GetLatestAsync(user.Id).Returns(_ =>
        {
            readWhileLocked.Add(_lock.Held);
            return token;
        });

        await _service.VerifyResetCodeAsync(new VerifyResetCodeRequest { Email = Email, Code = "654321" });

        Assert.Equal([true], readWhileLocked);
    }

    [Fact]
    public async Task VerifyEmail_WrongCodeOnALockedAccount_LooksLikeAnyWrongCode()
    {
        ExistingUser(verified: false, status: UserStatus.Locked);

        await Assert.ThrowsAsync<InvalidOrExpiredTokenException>(() =>
            _service.VerifyEmailAsync(new VerifyEmailRequest { Email = Email, Code = "000000" }));
    }

    [Theory]
    [MemberData(nameof(ClosedStatuses))]
    public async Task ForgotPassword_ClosedAccount_GetsNoCode(UserStatus status)
    {
        ExistingUser(status: status);

        await _service.ForgotPasswordAsync(new ForgotPasswordRequest { Email = Email });

        await _resetTokens.DidNotReceive().AddAsync(Arg.Any<PasswordResetToken>());
        await _emails.DidNotReceive().TrySendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task GitHubLogin_LockedAccountWithThatEmail_IsNotLinkedMailedOrSignedIn()
    {
        var user = ExistingUser(status: UserStatus.Locked);
        GitHubReturns(Email);

        await Assert.ThrowsAsync<AccountLockedException>(() => _service.GitHubLoginAsync("code", null));

        Assert.Null(user.GitHubId);
        Assert.Null(user.GitHubUsername);
        await _emails.DidNotReceive().TrySendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
        await _gitHubConnections.DidNotReceive().AddAsync(Arg.Any<GitHubConnection>());
        await _users.DidNotReceive().SaveChangesAsync();
        Assert.Empty(_issuedRefreshTokens);
    }

    [Fact]
    public async Task GitHubLogin_ReturningLockedGitHubUser_KeepsTheProfileAndGetsNoToken()
    {
        var user = ExistingUser(status: UserStatus.Locked);
        user.GitHubId = "gh-1";
        user.GitHubUsername = "old-name";
        user.AvatarUrl = "old.png";
        _users.GetByGitHubIdAsync("gh-1").Returns(user);
        GitHubReturns(Email);

        await Assert.ThrowsAsync<AccountLockedException>(() => _service.GitHubLoginAsync("code", null));

        Assert.Equal("old-name", user.GitHubUsername);
        Assert.Equal("old.png", user.AvatarUrl);
        await _gitHubConnections.DidNotReceive().AddAsync(Arg.Any<GitHubConnection>());
        Assert.Empty(_issuedRefreshTokens);
    }

    [Fact]
    public async Task GitHubLogin_ReturningActiveGitHubUser_SignsIn()
    {
        var user = ExistingUser();
        user.GitHubId = "gh-1";
        _users.GetByGitHubIdAsync("gh-1").Returns(user);
        GitHubReturns(Email);

        var response = await _service.GitHubLoginAsync("code", null);

        Assert.Equal("access-token", response.AccessToken);
        Assert.Equal("dev-gh", user.GitHubUsername);
    }
}
