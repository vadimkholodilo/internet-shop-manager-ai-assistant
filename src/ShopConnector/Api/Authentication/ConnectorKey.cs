namespace ShopConnector.Api.Authentication;

/// <summary>An API key a client sends as a bearer token, and what it may do (research R9).</summary>
/// <param name="Name">Who holds the key, for the logs; never the key itself.</param>
/// <param name="Scopes">Values of <see cref="Authentication.Scopes"/>.</param>
internal sealed record ConnectorKey(string Name, string Key, IReadOnlySet<string> Scopes)
{
    /// <summary>Never prints the key.</summary>
    public override string ToString() => $"{Name} ({string.Join(", ", Scopes)})";
}

/// <summary>What a key may do. Each operation requires one scope; the authorization policies carry the same names.</summary>
internal static class Scopes
{
    /// <summary>The catalog reads.</summary>
    public const string CatalogRead = "catalog:read";

    /// <summary>Reporting catalog changes.</summary>
    public const string EventsWrite = "events:write";

    public static IReadOnlyList<string> All { get; } = [CatalogRead, EventsWrite];
}
