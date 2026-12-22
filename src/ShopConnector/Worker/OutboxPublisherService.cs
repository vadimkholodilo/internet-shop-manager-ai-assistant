using ShopConnector.Application.Events;

namespace ShopConnector.Worker;

/// <summary>
/// Publishes stored changes in the background (research R6): runs <see cref="PublishPendingChanges"/> again at once
/// after a full batch, every 500 ms when nothing was pending, and after a broker or store failure backs off 1, 2, then
/// 5 seconds, so everything stored during an outage is published within 30 s of the broker's return (SC-005). Next to
/// it, <see cref="PurgePublishedChanges"/> runs at start and then every hour of the injected clock (FR-007).
/// </summary>
internal sealed class OutboxPublisherService(IServiceScopeFactory scopes, TimeProvider clock, ILogger<OutboxPublisherService> logger)
    : BackgroundService
{
    private static readonly TimeSpan PurgeInterval = TimeSpan.FromHours(1);

    // Real time on purpose: the clean-up test moves the injected clock by days, which must not stall publishing.
    private static readonly TimeSpan IdleDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan[] BackOff = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(PublishLoopAsync(stoppingToken), PurgeLoopAsync(stoppingToken));

    // The only wait on the injected clock, so the clean-up test can move time forward without stalling publishing.
    private async Task PurgeLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var purged = await scope.ServiceProvider.GetRequiredService<PurgePublishedChanges>().HandleAsync(stoppingToken);
                if (purged > 0)
                {
                    logger.LogInformation("Deleted {Count} notifications published more than {Retention} ago", purged, PurgePublishedChanges.Retention);
                }
            }
            catch (EventStoreUnavailableException e)
            {
                logger.LogWarning("The clean-up did not run: {Reason} It runs again in {Interval}", e.Message, PurgeInterval);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                logger.LogError(e, "The clean-up failed unexpectedly; it runs again in {Interval}", PurgeInterval);
            }

            try
            {
                await Task.Delay(PurgeInterval, clock, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task PublishLoopAsync(CancellationToken stoppingToken)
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
            catch (Exception e) when (e is EventBrokerUnavailableException or EventStoreUnavailableException or EventRejectedException)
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
