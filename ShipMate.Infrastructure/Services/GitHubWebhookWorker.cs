using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;

namespace ShipMate.Infrastructure.Services;

/// <summary>
/// Handles the pushes GitHub reported, one at a time. Whatever goes wrong with one is logged and the next is handled:
/// a single bad delivery must not stop the submits of everyone else.
/// </summary>
public class GitHubWebhookWorker : BackgroundService
{
    private readonly GitHubWebhookQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<GitHubWebhookWorker> _logger;

    public GitHubWebhookWorker(GitHubWebhookQueue queue, IServiceScopeFactory scopeFactory, ILogger<GitHubWebhookWorker> logger)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            await HandleAsync(job);
        }
    }

    // A fresh scope for each push: a context that failed to save still holds what it tried to save.
    public async Task HandleAsync(QueuedPush job)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IGitHubPushHandler>().HandleAsync(job.Push, job.DeliveryId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Couldn't handle GitHub delivery {DeliveryId}, a push to {Ref}.", job.DeliveryId, job.Push.Ref);
        }
    }
}
