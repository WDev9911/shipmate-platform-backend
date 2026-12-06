using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;
using ShipMate.Domain.Entities;

namespace ShipMate.Infrastructure.Services;

/// <summary>
/// Sorts the features of new checklists in the background, one list at a time. Whatever goes wrong (the AI is down, out
/// of quota or answers nonsense) is logged and nothing else: the features stay under the main journey.
/// </summary>
public class VerificationCategorizationWorker : BackgroundService
{
    private readonly VerificationCategorizationQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<VerificationCategorizationWorker> _logger;

    public VerificationCategorizationWorker(
        VerificationCategorizationQueue queue, IServiceScopeFactory scopeFactory,
        ILogger<VerificationCategorizationWorker> logger)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            await SortAsync(job, stoppingToken);
        }
    }

    public async Task SortAsync(QueuedCategorization job, CancellationToken stoppingToken)
    {
        try
        {
            IReadOnlyList<AiPlacement> placements;
            using (var scope = _scopeFactory.CreateScope())
            {
                placements = await Service(scope).ProposeAsync(job.WorkspaceId, job.SnapshotVersion, stoppingToken);
            }

            if (placements.Count == 0)
            {
                return;
            }

            try
            {
                await ApplyAsync(job, placements);
            }
            catch (VerificationChecklistConflictException)
            {
                // Someone changed the list in the same moment: read it again and apply once more.
                await ApplyAsync(job, placements);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The app is shutting down.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't sort the checklist of workspace {WorkspaceId}, version {Version}.",
                job.WorkspaceId, job.SnapshotVersion);
        }
    }

    // A fresh scope each time: a context that failed to save still holds what it tried to save.
    private async Task ApplyAsync(QueuedCategorization job, IReadOnlyList<AiPlacement> placements)
    {
        using var scope = _scopeFactory.CreateScope();
        await Service(scope).ApplyAsync(job.WorkspaceId, job.SnapshotVersion, placements);
    }

    private static IVerificationCategorizationService Service(IServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IVerificationCategorizationService>();
}
