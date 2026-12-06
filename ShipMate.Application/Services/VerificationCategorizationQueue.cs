using System.Threading.Channels;
using ShipMate.Application.Interfaces.Services;

namespace ShipMate.Application.Services;

public record QueuedCategorization(Guid WorkspaceId, int SnapshotVersion);

/// <summary>
/// In-memory work queue for new checklists. What is still waiting when the app stops is dropped: those features simply
/// stay under the main journey, where a Manager can move them.
/// </summary>
public class VerificationCategorizationQueue : IVerificationCategorizationQueue
{
    private readonly Channel<QueuedCategorization> _channel = Channel.CreateUnbounded<QueuedCategorization>();

    public ChannelReader<QueuedCategorization> Reader => _channel.Reader;

    public void Enqueue(Guid workspaceId, int snapshotVersion) =>
        _channel.Writer.TryWrite(new QueuedCategorization(workspaceId, snapshotVersion));
}
