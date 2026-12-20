using ShopClient;

namespace ShopConnector.Application.Health;

/// <summary>Whether the shop answers now, within a short limit, so a health check never hangs (research R8).</summary>
internal sealed class CheckShop(ICatalogReadingClient shop)
{
    /// <summary>How long the check waits for the shop.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    /// <returns>True when the shop answered within <see cref="Timeout"/>.</returns>
    public async Task<bool> HandleAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await shop.WaitUntilReadyAsync(Timeout, cancellationToken);
            return true;
        }
        catch (ShopUnavailableException)
        {
            return false;
        }
    }
}
