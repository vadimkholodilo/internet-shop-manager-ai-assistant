using Microsoft.Extensions.Logging;
using ShopClient.OpenCart;

namespace ShopClient;

/// <summary>
/// Creates the client for a shop type. Consumers never name a shop's client class, so a new shop needs no change in them.
/// The optional logger gets warnings about shop data a client leaves out (for example a category without a slug).
/// </summary>
public static class ShopClientFactory
{
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is null.</exception>
    /// <exception cref="UnsupportedShopException"><paramref name="type"/> is not a supported shop type.</exception>
    public static IShopClient CreateShopClient(ShopType type, ShopConnection connection, ILogger? logger = null) =>
        Create(type, connection, logger);

    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is null.</exception>
    /// <exception cref="UnsupportedShopException"><paramref name="type"/> is not supported or its client cannot load a catalog.</exception>
    public static ICatalogLoadingClient CreateCatalogLoadingClient(ShopType type, ShopConnection connection, ILogger? logger = null) =>
        CreateAs<ICatalogLoadingClient>(type, connection, logger, "loading a catalog");

    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is null.</exception>
    /// <exception cref="UnsupportedShopException"><paramref name="type"/> is not supported or its client cannot read a catalog.</exception>
    public static ICatalogReadingClient CreateCatalogReadingClient(ShopType type, ShopConnection connection, ILogger? logger = null) =>
        CreateAs<ICatalogReadingClient>(type, connection, logger, "reading a catalog");

    private static T CreateAs<T>(ShopType type, ShopConnection connection, ILogger? logger, string capability) where T : class
    {
        var client = Create(type, connection, logger);
        if (client is T capable)
        {
            return capable;
        }

        client.Dispose();
        throw new UnsupportedShopException($"The {type} shop does not support {capability}.");
    }

    private static IShopClient Create(ShopType type, ShopConnection connection, ILogger? logger)
    {
        ArgumentNullException.ThrowIfNull(connection);

        return type == ShopType.OpenCart
            ? new OpenCartClient(connection, logger)
            : throw new UnsupportedShopException(
                $"Unsupported shop type \"{type}\". Supported types: {string.Join(", ", ShopType.SupportedNames)}.");
    }
}
