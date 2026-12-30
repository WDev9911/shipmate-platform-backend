using Microsoft.EntityFrameworkCore;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;

namespace ShipMate.Infrastructure.Persistence.Repositories;

public class WorkspaceRepository : IWorkspaceRepository
{
    private readonly AppDbContext _context;

    public WorkspaceRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<Workspace?> GetByIdAsync(Guid id) =>
        await _context.Workspaces.FirstOrDefaultAsync(w => w.Id == id);

    public async Task<Workspace?> GetCurrentAsync(Guid id) =>
        await _context.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == id);

    // GitHub keeps the case a repository was created with; the Manager may have typed another when linking it.
    public async Task<List<Workspace>> GetByRepoAsync(long installationId, string owner, string name)
    {
        var lowerOwner = owner.ToLowerInvariant();
        var lowerName = name.ToLowerInvariant();
        return await _context.Workspaces
            .Where(w => w.GitHubInstallationId == installationId
                        && w.GitHubRepoOwner!.ToLower() == lowerOwner
                        && w.GitHubRepoName!.ToLower() == lowerName)
            .ToListAsync();
    }

    public async Task<List<MemberWorkspace>> GetByMemberUserIdAsync(Guid userId)
    {
        var rows = await _context.WorkspaceMembers
            .Where(m => m.UserId == userId && m.Status == WorkspaceMemberStatus.Active)
            .Join(_context.Workspaces, m => m.WorkspaceId, w => w.Id, (m, w) => new { w, m.Role })
            .OrderByDescending(x => x.w.CreatedAt)
            .ToListAsync();

        return rows.Select(x => new MemberWorkspace(x.w, x.Role)).ToList();
    }

    public async Task<List<WorkspaceStageFacts>> GetStageFactsAsync(IReadOnlyCollection<Guid> workspaceIds)
    {
        var rows = await _context.MvpSnapshots
            .Where(s => workspaceIds.Contains(s.WorkspaceId)
                && !_context.MvpSnapshots.Any(n => n.WorkspaceId == s.WorkspaceId && n.Version > s.Version))
            .Select(s => new
            {
                s.WorkspaceId,
                s.Version,
                Shipped = _context.ShipCards.Any(c => c.WorkspaceId == s.WorkspaceId && c.SnapshotVersion == s.Version),
                Newest = s.Features
                    .Where(f => f.Status == SnapshotFeatureStatus.Locked)
                    .Select(f => _context.BuildSubmissions
                        .Where(b => b.WorkspaceId == s.WorkspaceId && b.FeatureId == f.FeatureId)
                        .OrderByDescending(b => b.CreatedAt)
                        .Select(b => (BuildSubmissionStatus?)b.Status)
                        .FirstOrDefault())
                    .ToList()
            })
            .ToListAsync();

        return rows.Select(r => new WorkspaceStageFacts(r.WorkspaceId, r.Version, r.Shipped, r.Newest)).ToList();
    }

    public async Task<List<Guid>> GetReadyForLockIdsAsync(IReadOnlyCollection<Guid> workspaceIds) =>
        await _context.ProductDefinitions
            .Where(p => workspaceIds.Contains(p.WorkspaceId) && p.Status == ProductDefinitionStatus.ReadyForLock)
            .Select(p => p.WorkspaceId)
            .ToListAsync();

    public async Task<bool> IsActiveMemberOfAnyWorkspaceAsync(Guid userId) =>
        await _context.Workspaces.AnyAsync(w =>
            // Archiving takes nobody off the repository, so a linked one still counts.
            (w.Status == WorkspaceStatus.Active || w.GitHubInstallationId != null) &&
            _context.WorkspaceMembers.Any(m =>
                m.WorkspaceId == w.Id && m.UserId == userId &&
                m.Status == WorkspaceMemberStatus.Active));

    public async Task AddAsync(Workspace workspace) =>
        await _context.Workspaces.AddAsync(workspace);

    public void Update(Workspace workspace) =>
        _context.Workspaces.Update(workspace);

    public async Task<bool> SaveChangesAsync() =>
        await _context.SaveChangesAsync() > 0;
}
