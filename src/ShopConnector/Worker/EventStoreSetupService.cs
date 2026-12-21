using ShopConnector.Application.Events;

namespace ShopConnector.Worker;

/// <summary>
/// Prepares the event store in the background (research R4): applies the schema at start-up and, while the database is
/// down or late, retries after 1, 2, 5 and then every 5 seconds. Start-up and catalog reads never wait for it (FR-013).
/// </summary>
internal sealed class EventStoreSetupService(IServiceScopeFactory scopes, ILogger<EventStoreSetupService> logger) : BackgroundService
{
    private static readonly TimeSpan[] Delays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        for (var attempt = 0; !stoppingToken.IsCancellationRequested; attempt++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<PrepareEventStore>().HandleAsync(stoppingToken);
                logger.LogInformation("The event store is prepared");
                return;
            }
            catch (EventStoreUnavailableException)
            {
                var delay = Delays[Math.Min(attempt, Delays.Length - 1)];
                logger.LogWarning("The event store cannot be prepared yet; trying again in {Delay}", delay);
                try
                {
                    await Task.Delay(delay, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }
}
