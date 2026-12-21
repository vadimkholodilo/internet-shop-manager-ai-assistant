using ShopConnector.Application.Events;

namespace ShopConnector.Worker;

/// <summary>
/// Publishes stored changes in the background (research R6): runs <see cref="PublishPendingChanges"/> again at once
/// after a full batch, every 500 ms when nothing was pending, and after a broker or store failure backs off 1, 2, then
/// 5 seconds, so everything stored during an outage is published within 30 s of the broker's return (SC-005).
/// </summary>
internal sealed class OutboxPublisherService(IServiceScopeFactory scopes, ILogger<OutboxPublisherService> logger) : BackgroundService
{
    // Real time on purpose: the clean-up test moves the injected clock by days, which must not stall publishing.
    private static readonly TimeSpan IdleDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan[] BackOff = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan delay;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var published = await scope.ServiceProvider.GetRequiredService<PublishPendingChanges>().HandleAsync(stoppingToken);
                failures = 0;
                delay = published == PublishPendingChanges.BatchSize ? TimeSpan.Zero : IdleDelay;
            }
            catch (Exception e) when (e is EventBrokerUnavailableException or EventStoreUnavailableException)
            {
                delay = BackOff[Math.Min(failures, BackOff.Length - 1)];
                failures++;
                logger.LogWarning("Publishing stopped: {Reason} Trying again in {Delay}", e.Message, delay);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                // A bug must not end publishing for good; it is logged and retried like an outage.
                delay = BackOff[^1];
                logger.LogError(e, "Publishing failed unexpectedly; trying again in {Delay}", delay);
            }

            if (delay > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(delay, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }
}
