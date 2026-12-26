using System.Threading.Channels;
using ShipMate.Application.DTOs.Build;
using ShipMate.Application.Interfaces.Services;

namespace ShipMate.Application.Services;

public abstract record QueuedGitHubWork;

public record QueuedPush(GitHubPushEvent Push, string? DeliveryId) : QueuedGitHubWork;

public record QueuedPullRequest(GitHubPullRequestEvent PullRequest, string? DeliveryId) : QueuedGitHubWork;

public record QueuedMainCheck(MainCheck Check) : QueuedGitHubWork;

/// <summary>
/// In-memory work queue for what follows from GitHub: the events it reported and the checks of default branches. What is
/// still waiting when the app stops is lost. GitHub won't send an event again by itself: redeliver it from the App's
/// Recent Deliveries, or submit from the web. A lost check costs nothing: its bookmark didn't move, so the next one
/// covers it.
/// </summary>
public class GitHubWebhookQueue : IGitHubWebhookQueue
{
    private readonly Channel<QueuedGitHubWork> _channel = Channel.CreateUnbounded<QueuedGitHubWork>();

    public ChannelReader<QueuedGitHubWork> Reader => _channel.Reader;

    public void Enqueue(GitHubPushEvent push, string? deliveryId) =>
        _channel.Writer.TryWrite(new QueuedPush(push, deliveryId));

    public void Enqueue(GitHubPullRequestEvent pullRequest, string? deliveryId) =>
        _channel.Writer.TryWrite(new QueuedPullRequest(pullRequest, deliveryId));

    public void Enqueue(MainCheck check) =>
        _channel.Writer.TryWrite(new QueuedMainCheck(check));
}
