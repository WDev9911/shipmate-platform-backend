using Microsoft.Extensions.Logging;
using ShipMate.Application.DTOs.Build;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;

namespace ShipMate.Application.Services;

/// <summary>
/// Runs the checks of default branches. Only the GitHub worker calls it, one check at a time: two checks running side by
/// side would both start from the same bookmark and record the same commits twice.
/// </summary>
public class MainBranchCheckService : IMainBranchCheckService
{
    private readonly IWorkspaceRepository _workspaceRepository;
    private readonly IDirectPushDetector _directPushDetector;
    private readonly IGitHubWebhookQueue _queue;
    private readonly ILogger<MainBranchCheckService> _logger;

    public MainBranchCheckService(
        IWorkspaceRepository workspaceRepository, IDirectPushDetector directPushDetector, IGitHubWebhookQueue queue,
        ILogger<MainBranchCheckService> logger)
    {
        _workspaceRepository = workspaceRepository;
        _directPushDetector = directPushDetector;
        _queue = queue;
        _logger = logger;
    }

    public async Task<int> QueueForRepositoryAsync(
        long? installationId, string owner, string name, MainCheckTrigger trigger, string? before = null)
    {
        // Only deliveries to the App's webhook say which installation they come through.
        if (installationId is null)
        {
            return 0;
        }

        var watched = (await _workspaceRepository.GetByRepoAsync(installationId.Value, owner, name))
            .Where(IsWatched)
            .ToList();
        foreach (var workspace in watched)
        {
            _queue.Enqueue(new MainCheck(workspace.Id, trigger, before));
        }

        return watched.Count;
    }

    public async Task<MainCheck?> CheckAsync(MainCheck check)
    {
        // Read now, not when the check was queued: the workspace may have been unlinked or archived meanwhile.
        var workspace = await _workspaceRepository.GetByIdAsync(check.WorkspaceId);
        if (workspace is null || !IsWatched(workspace))
        {
            return null;
        }

        var again = await _directPushDetector.CheckMainAsync(workspace, check);
        if (again is not null)
        {
            _logger.LogInformation(
                "A commit on the main branch of workspace {WorkspaceId} has no pull request yet; looking again later.", workspace.Id);
        }

        // Unlinked or moved while we were talking to GitHub: the bookmark and the findings belong to the old repository,
        // and saving would hang them on the new one. Unlinking kept the old bookmark, so coming back looks again.
        var current = await _workspaceRepository.GetCurrentAsync(workspace.Id);
        if (current is null || current.GitHubInstallationId != workspace.GitHubInstallationId
            || current.GitHubRepoOwner != workspace.GitHubRepoOwner || current.GitHubRepoName != workspace.GitHubRepoName)
        {
            return null;
        }

        try
        {
            await _workspaceRepository.SaveChangesAsync();
        }
        catch (ThresholdChangeConflictException)
        {
            // A Manager changed the drift threshold in the same moment. Nothing was saved and the bookmark didn't move,
            // so the next check covers the same commits.
            _logger.LogInformation("The main branch check of workspace {WorkspaceId} met a threshold change and will run again later.",
                workspace.Id);
        }

        return again;
    }

    // Before the first Lock there is no scope to bypass: pushing straight to the main branch is how a project starts.
    // LOCK writes FirstLockedAt in the same save as the first snapshot.
    private static bool IsWatched(Workspace workspace) =>
        workspace.Status == WorkspaceStatus.Active
        && workspace.GovernanceSuspendedAt is null
        && workspace.FirstLockedAt is not null
        && workspace.GitHubInstallationId is not null
        && !string.IsNullOrEmpty(workspace.GitHubRepoOwner)
        && !string.IsNullOrEmpty(workspace.GitHubRepoName);
}
