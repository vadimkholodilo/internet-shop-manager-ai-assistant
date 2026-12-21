using ShopConnector.Application.Events;

namespace ShopConnector.Application.Health;

/// <summary>Whether the event store can take changes now (reachable and prepared), within a short limit (research R10).</summary>
internal sealed class CheckEventStore(ICatalogChangeOutbox outbox)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    public async Task<bool> HandleAsync(CancellationToken cancellationToken = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);
        try
        {
            return await outbox.IsReachableAsync(limit.Token);
        }
        catch (Exception e) when (e is EventStoreUnavailableException || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return false;
        }
    }
}
