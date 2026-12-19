using ShopClient;

namespace ShopConnector;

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

    private ConnectorOptions(Uri shopUrl, string shopReadApiKey, string connectorApiKey, ShopType shopType)
    {
        ShopUrl = shopUrl;
        ShopReadApiKey = shopReadApiKey;
        ConnectorApiKey = connectorApiKey;
        ShopType = shopType;
    }

    public Uri ShopUrl { get; }

    /// <summary>The shop's read-only key. The connector never receives the loader's full key (research R13).</summary>
    public string ShopReadApiKey { get; }

    /// <summary>The key consumers send as a bearer token.</summary>
    public string ConnectorApiKey { get; }

    public ShopType ShopType { get; }

    /// <exception cref="InvalidOperationException">A value is missing, blank or invalid; the message names the variable.</exception>
    public static ConnectorOptions From(IConfiguration configuration)
    {
        var url = Required(configuration, ShopUrlVariable);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var shopUrl) || (shopUrl.Scheme != Uri.UriSchemeHttp && shopUrl.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException($"{ShopUrlVariable} must be an absolute http or https address, got \"{url}\".");
        }

        var typeName = configuration[ShopTypeVariable];
        var shopType = ShopType.Default;
        if (!string.IsNullOrWhiteSpace(typeName) && !ShopType.TryParse(typeName, out shopType))
        {
            throw new InvalidOperationException(
                $"{ShopTypeVariable} \"{typeName}\" is not supported. Supported: {string.Join(", ", ShopType.SupportedNames)}.");
        }

        return new ConnectorOptions(shopUrl, Key(configuration, ShopReadApiKeyVariable), Key(configuration, ConnectorApiKeyVariable), shopType);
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
