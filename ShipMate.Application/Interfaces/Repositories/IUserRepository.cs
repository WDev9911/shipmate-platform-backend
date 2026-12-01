using ShipMate.Application.DTOs.Admin;
using ShipMate.Domain.Entities;

namespace ShipMate.Application.Interfaces.Repositories;

public interface IUserRepository
{
    Task<User?> GetByEmailAsync(string email);
    Task<User?> GetByIdAsync(Guid id);
    Task<User?> GetByGitHubIdAsync(string githubId);
    Task<(List<User> Items, int TotalCount)> GetPagedAsync(AdminUserQuery query);

    Task AddAsync(User user);
    Task<bool> SaveChangesAsync();

    /// <summary>
    /// Runs <paramref name="work"/> while no other request can do the same for this account: issue tokens, end all its
    /// sessions, or check one of its codes. Anything read before this call is forgotten, so the work must read again
    /// what it decides on. What it saves is kept only when it returns: an exception undoes it.
    /// Keep slow things (password hashing, emails, GitHub) outside. Calls can't be nested.
    /// </summary>
    Task<T> RunLockedAsync<T>(Guid userId, Func<Task<T>> work);
}
