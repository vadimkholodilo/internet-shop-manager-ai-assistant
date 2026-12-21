using ShopConnector.Application.Events;

namespace ShopConnector.Application.Health;

/// <summary>Whether a connection to the broker can be used now, within a short limit (research R10).</summary>
internal sealed class CheckBroker(ICatalogEventPublisher publisher)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    public async Task<bool> HandleAsync(CancellationToken cancellationToken = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);
        try
        {
            return await publisher.IsReachableAsync(limit.Token);
        }
        catch (Exception e) when (e is EventBrokerUnavailableException || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return false;
        }
    }
}
