using ShopClient;

namespace ShopConnector.Hosting;

/// <summary>
/// The connector's settings, from the environment. A missing or invalid value is a configuration mistake: start-up
/// stops with a message naming the variable instead of a connector that refuses every call later.
/// </summary>
internal sealed class ConnectorOptions
{
    public const string ShopUrlVariable = "SHOP_URL";
    public const string ShopReadApiKeyVariable = "SHOP_READ_API_KEY";
    public const string ConnectorApiKeyVariable = "CONNECTOR_API_KEY";
    public const string ShopTypeVariable = "SHOP_TYPE";

    private ConnectorOptions(ShopConnection shop, string connectorApiKey, ShopType shopType)
    {
        Shop = shop;
        ConnectorApiKey = connectorApiKey;
        ShopType = shopType;
    }

    /// <summary>
    /// The shop's address and read-only key. The connector never receives the loader's full key (research R13).
    /// Short timeout, one retry and a short Retry-After limit, so a hanging or overloaded shop becomes shop-unavailable well
    /// within 15 seconds (research R8): at most 5 s + 2 s pause + 5 s for a read.
    /// </summary>
    public ShopConnection Shop { get; }

    /// <summary>The key consumers send as a bearer token.</summary>
    public string ConnectorApiKey { get; }

    public ShopType ShopType { get; }

    /// <exception cref="InvalidOperationException">A value is missing, blank or invalid; the message names the variable.</exception>
    public static ConnectorOptions From(IConfiguration configuration)
    {
        var typeName = configuration[ShopTypeVariable];
        var shopType = ShopType.Default;
        if (!string.IsNullOrWhiteSpace(typeName) && !ShopType.TryParse(typeName, out shopType))
        {
            throw new InvalidOperationException(
                $"{ShopTypeVariable} \"{typeName}\" is not supported. Supported: {string.Join(", ", ShopType.SupportedNames)}.");
        }

        return new ConnectorOptions(ShopConnectionFrom(configuration), Key(configuration, ConnectorApiKeyVariable), shopType);
    }

    // ShopConnection owns the rules for a shop address and key; this only names the variable that broke them.
    private static ShopConnection ShopConnectionFrom(IConfiguration configuration)
    {
        var url = Required(configuration, ShopUrlVariable);
        var key = Required(configuration, ShopReadApiKeyVariable);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var shopUrl))
        {
            throw new InvalidOperationException($"{ShopUrlVariable} must be an absolute http or https address, got \"{url}\".");
        }

        try
        {
            return new ShopConnection(shopUrl, key) { RequestTimeout = TimeSpan.FromSeconds(5), MaxRetries = 1, MaxRetryAfter = TimeSpan.FromSeconds(2) };
        }
        catch (ArgumentException e)
        {
            var name = e.ParamName == "url" ? ShopUrlVariable : ShopReadApiKeyVariable;
            throw new InvalidOperationException($"{name}: {e.Message}", e);
        }
    }

    // A key travels in an Authorization header: a space or line break copied with it would break every call.
    private static string Key(IConfiguration configuration, string name)
    {
        var key = Required(configuration, name);
        return key.Any(c => c is <= ' ' or > '~')
            ? throw new InvalidOperationException($"{name} must consist of visible ASCII characters only.")
            : key;
    }

    private static string Required(IConfiguration configuration, string name)
    {
        var value = configuration[name];
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"{name} is required. Set it in the environment.")
            : value.Trim();
    }
}
