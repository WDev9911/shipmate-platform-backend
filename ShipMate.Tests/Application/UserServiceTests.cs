using AutoMapper;
using NSubstitute;
using ShipMate.Application.DTOs.Users;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;
using ShipMate.Domain.Entities;

namespace ShipMate.Tests.Application;

// Changing the password of the signed-in account.
public class UserServiceTests
{
    private readonly IUserRepository _users = Substitute.For<IUserRepository>();
    private readonly IRefreshTokenRepository _refreshTokens = Substitute.For<IRefreshTokenRepository>();
    private readonly IPasswordResetTokenRepository _resetTokens = Substitute.For<IPasswordResetTokenRepository>();
    private readonly IPasswordHasher _hasher = Substitute.For<IPasswordHasher>();
    private readonly FakeAccountLock _lock;
    private readonly UserService _service;

    private readonly User _user = new() { Email = "dev@example.com", HasPassword = true, PasswordHash = "hash:Old@12345" };
    private User? _storedByAnotherRequest;

    public UserServiceTests()
    {
        _lock = new FakeAccountLock(_users);
        _lock.Runs<bool>();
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
        _users.GetByIdAsync(_user.Id).Returns(_ => _lock.Held ? _storedByAnotherRequest ?? _user : _user);

        _service = new UserService(_users, _refreshTokens, _resetTokens, _hasher, Substitute.For<IMapper>());
    }

    private Task ChangeAsync(string current = "Old@12345") =>
        _service.ChangePasswordAsync(_user.Id, new ChangePasswordRequest { CurrentPassword = current, NewPassword = "New@12345" });

    private async Task AssertNothingEnded()
    {
        await _refreshTokens.DidNotReceive().RevokeAllForUserAsync(Arg.Any<Guid>());
        await _resetTokens.DidNotReceive().InvalidateAllUnusedForUserAsync(Arg.Any<Guid>());
    }

    [Fact]
    public async Task ChangePassword_EndsEverySessionAndEveryUnusedResetCode()
    {
        var endedWhileLocked = new List<bool>();
        _refreshTokens.When(r => r.RevokeAllForUserAsync(_user.Id)).Do(_ => endedWhileLocked.Add(_lock.Held));
        _resetTokens.When(r => r.InvalidateAllUnusedForUserAsync(_user.Id)).Do(_ => endedWhileLocked.Add(_lock.Held));

        await ChangeAsync();

        Assert.Equal("hash:New@12345", _user.PasswordHash);
        Assert.Equal([true, true], endedWhileLocked);
    }

    [Fact]
    public async Task ChangePassword_WrongCurrentPassword_ChangesNothing()
    {
        await Assert.ThrowsAsync<IncorrectPasswordException>(() => ChangeAsync(current: "Wrong@12345"));

        Assert.Equal("hash:Old@12345", _user.PasswordHash);
        await AssertNothingEnded();
    }

    // A reset finished between checking the old password and saving the new one: the reset must not be undone.
    [Fact]
    public async Task ChangePassword_WhenAnotherRequestChangedItFirst_IsRefused()
    {
        _storedByAnotherRequest = new User { Id = _user.Id, HasPassword = true, PasswordHash = "hash:Reset@12345" };

        await Assert.ThrowsAsync<IncorrectPasswordException>(() => ChangeAsync());

        Assert.Equal("hash:Reset@12345", _storedByAnotherRequest.PasswordHash);
        await AssertNothingEnded();
    }

    [Fact]
    public async Task ChangePassword_GitHubOnlyAccount_IsRefused()
    {
        _user.HasPassword = false;
        _user.PasswordHash = null;

        await Assert.ThrowsAsync<NoPasswordSetException>(() => ChangeAsync());
        await AssertNothingEnded();
    }
}
