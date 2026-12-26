using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;

namespace ShipMate.Infrastructure.Services;

/// <summary>
/// Runs the GitHub work one job at a time: the pushes GitHub reported and the checks of default branches. Whatever goes
/// wrong with one job is logged and the next is run: a single bad delivery must not stop everyone else's.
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

    // A fresh scope for each job: a context that failed to save still holds what it tried to save.
    public async Task HandleAsync(QueuedGitHubWork job)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var services = scope.ServiceProvider;
            switch (job)
            {
                case QueuedPush push:
                    await services.GetRequiredService<IGitHubPushHandler>().HandleAsync(push.Push, push.DeliveryId);
                    break;
                case QueuedMainCheck main:
                    await services.GetRequiredService<IMainBranchCheckService>().CheckAsync(main.Check);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Couldn't finish {Job}.", Describe(job));
        }
    }

    private static string Describe(QueuedGitHubWork job) => job switch
    {
        QueuedPush push => $"GitHub delivery {push.DeliveryId}, a push to {push.Push.Ref}",
        QueuedMainCheck main => $"the main branch check of workspace {main.Check.WorkspaceId}",
        _ => job.GetType().Name
    };
}
