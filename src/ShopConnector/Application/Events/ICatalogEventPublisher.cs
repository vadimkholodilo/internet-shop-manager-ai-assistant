namespace ShopConnector.Application.Events;

/// <summary>Passes stored changes to the consumers' broker.</summary>
internal interface ICatalogEventPublisher
{
    /// <summary>Publishes one change and completes only after the broker confirmed it.</summary>
    /// <exception cref="EventBrokerUnavailableException">The broker is unreachable or did not confirm the event.</exception>
    /// <exception cref="EventRejectedException">The broker is reachable but refused this event.</exception>
    Task PublishAsync(PendingChange change, CancellationToken cancellationToken = default);

    /// <summary>Whether a connection to the broker can be used now. Never throws for an unreachable broker.</summary>
    Task<bool> IsReachableAsync(CancellationToken cancellationToken = default);
}
