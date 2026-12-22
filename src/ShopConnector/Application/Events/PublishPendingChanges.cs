using Microsoft.Extensions.Logging;

namespace ShopConnector.Application.Events;

/// <summary>
/// Publishes the oldest stored changes, in the order they were stored, and records which were confirmed (research R6).
/// A change is marked published only after the broker confirmed it, so none is lost; a crash between the two repeats
/// it, which the contract allows (at-least-once). A change the broker refuses (not an outage: it is reachable) stops
/// the run like an outage, but after <see cref="MaxRejections"/> refusals in a row it is skipped, logged as an error,
/// so one event that can never be taken does not hold up every later one.
/// </summary>
internal sealed class PublishPendingChanges(
    ICatalogChangeOutbox outbox, ICatalogEventPublisher publisher, EventRejections rejections, TimeProvider clock,
    ILogger<PublishPendingChanges> logger)
{
    /// <summary>How many changes one run takes.</summary>
    public const int BatchSize = 100;

    /// <summary>How many refusals in a row skip a change. With the publisher's back-off of 1, 2, 5, 5 s, about 13 s of trying.</summary>
    public const int MaxRejections = 5;

    /// <returns>How many changes were published or skipped.</returns>
    /// <exception cref="EventBrokerUnavailableException">The broker stopped taking events; those confirmed before are marked.</exception>
    /// <exception cref="EventRejectedException">The broker refused a change, not yet often enough to skip it; those confirmed before are marked.</exception>
    /// <exception cref="EventStoreUnavailableException">The store cannot be used now.</exception>
    public async Task<int> HandleAsync(CancellationToken cancellationToken = default)
    {
        var pending = await outbox.TakePendingAsync(BatchSize, cancellationToken);
        var done = new List<string>(pending.Count);
        try
        {
            foreach (var change in pending)
            {
                var eventId = change.Change.EventId;
                try
                {
                    await publisher.PublishAsync(change, cancellationToken);
                }
                catch (EventRejectedException) when (rejections.Record(eventId) >= MaxRejections)
                {
                    logger.LogError(
                        "The broker refused event {EventId} ({EntityType} {EntityId} {Change}) {Count} times in a row; it is skipped and not published",
                        eventId, change.Change.EntityType, change.Change.EntityId, change.Change.Change, MaxRejections);
                }
                rejections.Forget(eventId);
                done.Add(eventId);
            }
        }
        finally
        {
            // Also after a failure: the ones the broker confirmed are not published again. The first failure stops the
            // run, so the order is kept.
            if (done.Count > 0)
            {
                await outbox.MarkPublishedAsync(done, clock.GetUtcNow(), CancellationToken.None);
            }
        }
        return done.Count;
    }
}
