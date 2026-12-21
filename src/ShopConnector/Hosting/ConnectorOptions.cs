using Npgsql;
using ShopClient;
using ShopConnector.Api.Authentication;

namespace ShopConnector.Hosting;

/// <summary>
/// The connector's settings, from the environment. A missing or invalid value is a configuration mistake: start-up
/// stops with a message naming the variable instead of a connector that refuses every call later.
/// </summary>
internal sealed class ConnectorOptions
{
    public const string ShopUrlVariable = "SHOP_URL";
    public const string ShopReadApiKeyVariable = "SHOP_READ_API_KEY";
    public const string ShopTypeVariable = "SHOP_TYPE";
    public const string KeysSection = "CONNECTOR_KEYS";
    public const string EventStoreVariable = "CONNECTOR_DB_CONNECTION_STRING";
    public const string BrokerUrlVariable = "CONNECTOR_BROKER_URL";

    /// <summary>The variable feature 004 used for its one key; no longer read, only named in a hint.</summary>
    private const string FormerKeyVariable = "CONNECTOR_API_KEY";

    private ConnectorOptions(ShopConnection shop, IReadOnlyList<ConnectorKey> keys, ShopType shopType, string eventStore, Uri brokerUrl)
    {
        Shop = shop;
        Keys = keys;
        ShopType = shopType;
        EventStoreConnectionString = eventStore;
        BrokerUrl = brokerUrl;
    }

    /// <summary>
    /// The shop's address and read-only key. The connector never receives the loader's full key (research R13).
    /// Short timeout, one retry and a short Retry-After limit, so a hanging or overloaded shop becomes shop-unavailable well
    /// within 15 seconds (research R8): at most 5 s + 2 s pause + 5 s for a read.
    /// </summary>
    public ShopConnection Shop { get; }

    /// <summary>The keys clients send as bearer tokens, each with its scopes (research R9).</summary>
    public IReadOnlyList<ConnectorKey> Keys { get; }

    public ShopType ShopType { get; }

    /// <summary>The Npgsql connection string of the connector's own database (never logged).</summary>
    public string EventStoreConnectionString { get; }

    /// <summary>The broker's AMQP address, with credentials (never logged).</summary>
    public Uri BrokerUrl { get; }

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

        return new ConnectorOptions(ShopConnectionFrom(configuration), KeysFrom(configuration), shopType, EventStoreFrom(configuration), BrokerUrlFrom(configuration));
    }

    /// <summary>The environment form of a key setting, the one people write: CONNECTOR_KEYS__0__KEY.</summary>
    public static string KeyVariable(string index, string field) => $"{KeysSection}__{index}__{field}";

    // An indexed list walked by hand: the reflection-based binder is avoided on purpose.
    private static List<ConnectorKey> KeysFrom(IConfiguration configuration)
    {
        var keys = new List<ConnectorKey>();
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in configuration.GetSection(KeysSection).GetChildren())
        {
            var nameVariable = KeyVariable(entry.Key, "NAME");
            var keyVariable = KeyVariable(entry.Key, "KEY");
            var scopesVariable = KeyVariable(entry.Key, "SCOPES");

            var name = Required(entry["NAME"], nameVariable);
            var key = Visible(Required(entry["KEY"], keyVariable), keyVariable);
            if (!variables.TryAdd(key, keyVariable))
            {
                throw new InvalidOperationException($"{keyVariable} repeats the key of {variables[key]}; every key must be different.");
            }

            var scopes = Required(entry["SCOPES"], scopesVariable)
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (scopes.Length == 0)
            {
                throw new InvalidOperationException($"{scopesVariable} must name at least one scope: {string.Join(", ", Scopes.All)}.");
            }
            foreach (var scope in scopes.Where(scope => !Scopes.All.Contains(scope)))
            {
                throw new InvalidOperationException($"{scopesVariable} names the unknown scope \"{scope}\". Known scopes: {string.Join(", ", Scopes.All)}.");
            }

            keys.Add(new ConnectorKey(name, key, scopes.ToHashSet(StringComparer.Ordinal)));
        }

        return keys.Count > 0
            ? keys
            : throw new InvalidOperationException(
                $"{KeyVariable("0", "KEY")} is required: configure at least one key with {KeyVariable("<n>", "NAME")}, "
                + $"{KeyVariable("<n>", "KEY")} and {KeyVariable("<n>", "SCOPES")} ({FormerKeyVariable} is no longer read).");
    }

    private static string EventStoreFrom(IConfiguration configuration)
    {
        var value = Required(configuration[EventStoreVariable], EventStoreVariable);
        try
        {
            _ = new NpgsqlConnectionStringBuilder(value);
            return value;
        }
        catch (Exception e) when (e is ArgumentException or FormatException or KeyNotFoundException)
        {
            // The message of the parser may quote the value, which can hold a password; it is not passed on.
            throw new InvalidOperationException($"{EventStoreVariable} is not a valid PostgreSQL connection string.");
        }
    }

    private static Uri BrokerUrlFrom(IConfiguration configuration)
    {
        var value = Required(configuration[BrokerUrlVariable], BrokerUrlVariable);
        return Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme is "amqp" or "amqps"
            ? url
            // The value holds the broker password: it is not repeated.
            : throw new InvalidOperationException($"{BrokerUrlVariable} must be an absolute amqp:// or amqps:// address.");
    }

    // ShopConnection owns the rules for a shop address and key; this only names the variable that broke them.
    private static ShopConnection ShopConnectionFrom(IConfiguration configuration)
    {
        var url = Required(configuration[ShopUrlVariable], ShopUrlVariable);
        var key = Required(configuration[ShopReadApiKeyVariable], ShopReadApiKeyVariable);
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
    private static string Visible(string key, string name) =>
        key.Any(c => c is <= ' ' or > '~')
            ? throw new InvalidOperationException($"{name} must consist of visible ASCII characters only.")
            : key;

    private static string Required(string? value, string name) =>
        string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"{name} is required. Set it in the environment.")
            : value.Trim();
}
