using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ShopConnector.Application.Events;

namespace ShopConnector.Messaging;

/// <summary>
/// The body of an event on the broker (contracts/catalog-event.v1.schema.json). The only place that decides how an event
/// looks on the wire; adding a field is allowed within v1, changing one needs catalog.events.v2.
/// </summary>
internal sealed record CatalogEventMessage(string EventId, string EntityType, string EntityId, string Change, string OccurredAt, string ReceivedAt)
{
    /// <summary>UTC, with only the fraction digits needed: 2026-12-20T07:15:00Z, 2026-12-20T07:15:00.412Z.</summary>
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'";

    public static CatalogEventMessage From(PendingChange pending) => new(
        pending.Change.EventId,
        CatalogEventRouting.EntityTypeName(pending.Change.EntityType),
        pending.Change.EntityId,
        CatalogEventRouting.ChangeName(pending.Change.Change),
        Utc(pending.Change.OccurredAt),
        Utc(pending.ReceivedAt));

    public byte[] ToUtf8Json() => JsonSerializer.SerializeToUtf8Bytes(this, MessagingJsonContext.Default.CatalogEventMessage);

    private static string Utc(DateTimeOffset time) => time.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CatalogEventMessage))]
internal sealed partial class MessagingJsonContext : JsonSerializerContext;
