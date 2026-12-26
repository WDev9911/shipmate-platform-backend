using System.Threading.Channels;
using ShipMate.Application.DTOs.Build;
using ShipMate.Application.Interfaces.Services;

namespace ShipMate.Application.Services;

public record QueuedPush(GitHubPushEvent Push, string? DeliveryId);

/// <summary>
/// In-memory work queue for pushes GitHub reported. What is still waiting when the app stops is lost and GitHub won't
/// send it again by itself: redeliver it from the App's Recent Deliveries, or submit from the web.
/// </summary>
public class GitHubWebhookQueue : IGitHubWebhookQueue
{
    private readonly Channel<QueuedPush> _channel = Channel.CreateUnbounded<QueuedPush>();

    public ChannelReader<QueuedPush> Reader => _channel.Reader;

    public void Enqueue(GitHubPushEvent push, string? deliveryId) =>
        _channel.Writer.TryWrite(new QueuedPush(push, deliveryId));
}
