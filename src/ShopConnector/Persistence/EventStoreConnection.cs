using System.Data.Common;
using Npgsql;

namespace ShopConnector.Persistence;

/// <summary>The limits the connector puts on its database unless the connection string sets its own (research R5).</summary>
internal static class EventStoreConnection
{
    /// <summary>
    /// Adds a 3 s connection timeout and a 5 s command timeout, so an unreachable or hanging database becomes
    /// event-store-unavailable well within 10 s (SC-004), and turns off the GSS encryption probe, which needs a Kerberos
    /// library the runtime image does not have (research R3).
    /// </summary>
    public static string WithDefaults(string connectionString)
    {
        var given = new DbConnectionStringBuilder { ConnectionString = connectionString };
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        if (!given.ContainsKey("Timeout"))
        {
            builder.Timeout = 3;
        }
        if (!given.ContainsKey("Command Timeout") && !given.ContainsKey("CommandTimeout"))
        {
            builder.CommandTimeout = 5;
        }
        if (!given.ContainsKey("Gss Encryption Mode") && !given.ContainsKey("GssEncryptionMode"))
        {
            builder.GssEncryptionMode = GssEncryptionMode.Disable;
        }
        return builder.ConnectionString;
    }
}
