using Microsoft.EntityFrameworkCore;
using ShipMate.Application.DTOs.Admin;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Domain.Entities;

namespace ShipMate.Infrastructure.Persistence.Repositories;

public class UserRepository : IUserRepository
{
    private readonly AppDbContext _context;

    public UserRepository(AppDbContext context)
    {
        _context = context;
    }

    // Letter case does not tell two email addresses apart, and Postgres "=" would.
    public async Task<User?> GetByEmailAsync(string email) =>
        await _context.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == email.ToLower());

    public async Task<User?> GetByIdAsync(Guid id) =>
        await _context.Users.FirstOrDefaultAsync(u => u.Id == id);

    public async Task<User?> GetByGitHubIdAsync(string githubId) =>
        await _context.Users.FirstOrDefaultAsync(u => u.GitHubId == githubId);

    public async Task<(List<User> Items, int TotalCount)> GetPagedAsync(AdminUserQuery filter)
    {
        var query = _context.Users.AsQueryable();

        if (filter.Role is { } role)
        {
            query = query.Where(u => u.Role == role);
        }

        if (filter.Status is { } status)
        {
            query = query.Where(u => u.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            // % and _ in what the admin typed are letters to look for, not wildcards.
            var pattern = $"%{EscapeLike(filter.Search.Trim())}%";
            query = query.Where(u =>
                EF.Functions.ILike(u.Email, pattern, "\\") || EF.Functions.ILike(u.DisplayName, pattern, "\\"));
        }

        var ordered = query.OrderByDescending(u => u.CreatedAt);
        var totalCount = await ordered.CountAsync();
        var items = await ordered
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync();

        return (items, totalCount);
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    public async Task AddAsync(User user) =>
        await _context.Users.AddAsync(user);

    public async Task<bool> SaveChangesAsync()
    {
        try
        {
            return await _context.SaveChangesAsync() > 0;
        }
        // Two registrations of one address at the same time both pass the lookup; the index stops the second.
        catch (DbUpdateException ex) when (UniqueViolation.Matches(ex, UniqueViolation.EmailIgnoringCaseIndex))
        {
            throw new EmailAlreadyExistsException();
        }
    }

    public async Task<T> RunLockedAsync<T>(Guid userId, Func<Task<T>> work)
    {
        if (_context.ChangeTracker.HasChanges())
        {
            throw new InvalidOperationException("Save pending changes before locking an account.");
        }

        await using var transaction = await _context.Database.BeginTransactionAsync();

        // NO KEY UPDATE: rows that point at this user can still be added by other requests.
        await _context.Database.ExecuteSqlAsync($"SELECT 1 FROM users WHERE id = {userId} FOR NO KEY UPDATE");

        // EF Core returns an entity it already knows as it was first read (the token check reads the user on every
        // request), so without this the work would decide on data from before the lock.
        _context.ChangeTracker.Clear();

        var result = await work();
        await transaction.CommitAsync();
        return result;
    }
}
