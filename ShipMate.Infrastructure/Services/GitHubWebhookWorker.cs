using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ShipMate.Application.DTOs.Build;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;

namespace ShipMate.Infrastructure.Services;

/// <summary>
/// Runs the GitHub work one job at a time: the events GitHub reported and the checks of default branches. Whatever goes
/// wrong with one job is logged and the next is run: a single bad delivery must not stop everyone else's.
/// </summary>
public class GitHubWebhookWorker : BackgroundService
{
    private readonly GitHubWebhookQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<GitHubWebhookWorker> _logger;

    // How long GitHub gets to link a merged pull request to its commits before a commit without one is recorded. A guess:
    // measure it against GitHub before relying on it.
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(30);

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
            await HandleAsync(job, stoppingToken);
        }
    }

    // A fresh scope for each job: a context that failed to save still holds what it tried to save.
    public async Task HandleAsync(QueuedGitHubWork job, CancellationToken stoppingToken = default)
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
                case QueuedPullRequest pullRequest:
                    await services.GetRequiredService<IGitHubPullRequestHandler>()
                        .HandleAsync(pullRequest.PullRequest, pullRequest.DeliveryId);
                    break;
                case QueuedMainCheck main:
                    var again = await services.GetRequiredService<IMainBranchCheckService>().CheckAsync(main.Check);
                    if (again is not null)
                    {
                        ScheduleRetry(again, stoppingToken);
                    }

                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Couldn't finish {Job}.", Describe(job));
        }
    }

    // The wait doesn't hold up the queue: what comes in meanwhile is handled as usual. A retry lost when the app stops
    // costs nothing: the bookmark didn't move, so the next check covers the same commits.
    private void ScheduleRetry(MainCheck check, CancellationToken stoppingToken) =>
        _ = Task.Delay(RetryDelay, stoppingToken).ContinueWith(
            _ => _queue.Enqueue(check), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);

    private static string Describe(QueuedGitHubWork job) => job switch
    {
        QueuedPush push => $"GitHub delivery {push.DeliveryId}, a push to {push.Push.Ref}",
        QueuedPullRequest pullRequest =>
            $"GitHub delivery {pullRequest.DeliveryId}, pull request #{pullRequest.PullRequest.PullRequest.Number} {pullRequest.PullRequest.Action}",
        QueuedMainCheck main => $"the main branch check of workspace {main.Check.WorkspaceId}",
        _ => job.GetType().Name
    };
}
