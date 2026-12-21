using System.Text.Json;
using System.Text.RegularExpressions;
using Json.Schema;
using ShopConnector.Application.Events;
using ShopConnector.Messaging;

namespace ShopConnector.UnitTests;

/// <summary>
/// SC-008, research R12: what the publisher sends is what the committed event contract says. The body of each kind of
/// event, serialized by the publisher's own code, is valid against contracts/catalog-event.v1.schema.json, and the routing
/// keys and types the code can produce are exactly those listed in contracts/catalog-events.v1.asyncapi.yaml.
/// </summary>
public sealed partial class EventContractTests : UnitTest
{
    private static readonly DateTimeOffset ReceivedAt = new(2026, 12, 20, 7, 15, 0, 412, TimeSpan.Zero);

    public static TheoryData<string, string> EachKind => new()
    {
        { "product", "changed" },
        { "product", "deleted" },
        { "category", "changed" },
        { "category", "deleted" },
    };

    [Theory]
    [MemberData(nameof(EachKind))]
    public void EachKindOfEventIsValidAgainstTheSchema(string entityType, string change)
    {
        var body = Serialize(Pending(entityType, change, new DateTimeOffset(2026, 12, 20, 10, 15, 0, TimeSpan.FromHours(3))));

        var result = Schema().Evaluate(body, new EvaluationOptions { OutputFormat = OutputFormat.List, RequireFormatValidation = true });

        Assert.True(result.IsValid, string.Join("; ", (result.Details ?? []).Where(d => d.Errors is not null)
            .SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation}: {e.Value}"))));
    }

    [Fact]
    public void TimesAreSentInUtc()
    {
        var body = Serialize(Pending("product", "changed", new DateTimeOffset(2026, 12, 20, 10, 15, 0, TimeSpan.FromHours(3))));

        Assert.Equal("2026-12-20T07:15:00Z", body.GetProperty("occurredAt").GetString());
        Assert.Equal("2026-12-20T07:15:00.412Z", body.GetProperty("receivedAt").GetString());
    }

    [Fact]
    public void TheRoutingKeysAndTypesAreTheOnesTheContractLists()
    {
        var asyncApi = File.ReadAllText(Repository.Contract("catalog-events.v1.asyncapi.yaml"));
        var operations = asyncApi[asyncApi.IndexOf("\noperations:", StringComparison.Ordinal)..asyncApi.IndexOf("\ncomponents:", StringComparison.Ordinal)];
        var listedKeys = OperationKey().Matches(operations).Select(m => m.Groups[1].Value).Order().ToList();
        var listedTypes = MessageName().Matches(asyncApi).Select(m => m.Groups[1].Value).Order().ToList();

        var kinds = EachKind.Select(row => Pending((string)row[0], (string)row[1], ReceivedAt).Change).ToList();

        Assert.Equal(listedKeys, kinds.Select(CatalogEventRouting.RoutingKey).Order().ToList());
        Assert.Equal(listedTypes, kinds.Select(CatalogEventRouting.Type).Order().ToList());
        Assert.Contains($"address: {CatalogEventRouting.Exchange}", asyncApi);
    }

    private static PendingChange Pending(string entityType, string change, DateTimeOffset occurredAt) =>
        new(new CatalogChange(
            "oc-7f3a-0001",
            entityType == "product" ? CatalogEntityType.Product : CatalogEntityType.Category,
            "ABC-1",
            change == "changed" ? CatalogChangeKind.Changed : CatalogChangeKind.Deleted,
            occurredAt), ReceivedAt, 1);

    private static JsonElement Serialize(PendingChange pending) =>
        JsonDocument.Parse(CatalogEventMessage.From(pending).ToUtf8Json()).RootElement.Clone();

    // Loaded once: the schema's $id registers it for the whole process.
    private static readonly Lazy<JsonSchema> LoadedSchema = new(() => JsonSchema.FromText(File.ReadAllText(Repository.Contract("catalog-event.v1.schema.json"))));

    private static JsonSchema Schema() => LoadedSchema.Value;

    [GeneratedRegex(@"^  ([a-z]+\.[a-z]+):\s*$", RegexOptions.Multiline)]
    private static partial Regex OperationKey();

    [GeneratedRegex(@"^      name: (catalog\.[a-z]+\.[a-z]+)\s*$", RegexOptions.Multiline)]
    private static partial Regex MessageName();
}
