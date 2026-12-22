using System.Net;

namespace ShopConnector.UnitTests;

/// <summary>
/// User Story 3 (FR-002, FR-003): a batch is validated whole, every problem is named by position, and an invalid batch
/// stores nothing. The connector here has no database, so a 400 proves the rules run before anything is stored, and a
/// batch that passes them gets 503 from the store instead.
/// </summary>
public sealed class EventValidationTests : UnitTest
{
    private static readonly string Long101 = new('e', 101);
    private static readonly string Long256 = new('s', 256);

    public static TheoryData<string, Field> EachInvalidField => new()
    {
        { Batch(Notification(eventId: Missing)), Field.EventId },
        { Batch(Notification(eventId: "")), Field.EventId },
        { Batch(Notification(eventId: Long101)), Field.EventId },
        { Batch(Notification(entityType: Missing)), Field.EntityType },
        { Batch(Notification(entityType: "order")), Field.EntityType },
        { Batch(Notification(entityId: Missing)), Field.EntityId },
        { Batch(Notification(entityId: "")), Field.EntityId },
        { Batch(Notification(entityId: Long256)), Field.EntityId },
        // Text PostgreSQL refuses or UTF-8 cannot carry would fail on every retry, so it is refused up front.
        { Batch(Notification(eventId: "ut-\u0000-nul")), Field.EventId },
        { Batch(Notification(eventId: "ut-\u001b-escape")), Field.EventId },
        { Batch(Notification(entityId: "SKU-\u0000")), Field.EntityId },
        { Batch(Notification(entityId: "SKU-\n-1")), Field.EntityId },
        { Batch(Notification(change: Missing)), Field.Change },
        { Batch(Notification(change: "created")), Field.Change },
        { Batch(Notification(occurredAt: Missing)), Field.OccurredAt },
        { Batch(Notification(occurredAt: "not a date")), Field.OccurredAt },
        { Batch(Notification(occurredAt: "2026-12-20T10:00:00")), Field.OccurredAt },
    };

    [Theory]
    [MemberData(nameof(EachInvalidField))]
    public async Task AnInvalidFieldIsNamedByItsPosition(string batch, Field field) =>
        await AssertInvalidAsync(batch, ErrorKey(0, field));

    public static TheoryData<string> EachInvalidCount => new()
    {
        Batch(),
        Batch([.. Enumerable.Range(0, 101).Select(_ => Notification())]),
        BatchWithoutEvents,
    };

    [Theory]
    [MemberData(nameof(EachInvalidCount))]
    public async Task ABatchMustHoldOneToAHundredNotifications(string batch) =>
        await AssertInvalidAsync(batch, EventsErrorKey);

    [Fact]
    public async Task AnEventIdRepeatedInTheBatchIsNamedAtItsLaterPosition()
    {
        const string repeated = "ut-repeated";

        await AssertInvalidAsync(Batch(Notification(), Notification(eventId: repeated), Notification(eventId: repeated)), ErrorKey(2, Field.EventId));
    }

    public static TheoryData<string> EachUnreadableBody => new()
    {
        Batch(WithUnknownProperty(Notification())),
        "{\"events\": [",
        "null",
        // An unpaired surrogate (written as a JSON escape: .NET cannot serialize one) is not valid JSON text.
        Batch(Notification(entityId: "SKU-LONE")).Replace("SKU-LONE", "SKU-\\ud800", StringComparison.Ordinal),
        Batch(Notification(entityId: "SKU-LONE")).Replace("SKU-LONE", "\\udc00-SKU", StringComparison.Ordinal),
    };

    [Theory]
    [MemberData(nameof(EachUnreadableBody))]
    public async Task ABodyThatIsNotABatchIsNamedAsTheBody(string body) =>
        await AssertInvalidAsync(body, BodyErrorKey);

    [Fact]
    public async Task EveryProblemInTheBatchIsListed() =>
        await AssertInvalidAsync(
            Batch(Notification(entityType: "order"), Notification(), Notification(), Notification(entityId: "")),
            ErrorKey(0, Field.EntityType), ErrorKey(3, Field.EntityId));

    public static TheoryData<string> EachBoundaryValue => new()
    {
        Batch(Notification(eventId: new string('e', 100), entityId: new string('s', 255))),
        Batch([.. Enumerable.Range(0, 100).Select(_ => Notification())]),
        Batch(Notification(occurredAt: "1990-01-01T00:00:00Z"), Notification(occurredAt: "2090-12-31T23:59:59.9999999-12:00")),
        // RFC 3339 also allows a lower-case "t" and "z" and more than 7 fraction digits.
        Batch(Notification(occurredAt: "2026-12-20T10:15:00z"), Notification(occurredAt: "2026-12-20T10:15:00.123456789+03:00")),
        Batch(Notification(occurredAt: "2026-12-20t10:15:00z")),
        // A pair of surrogates (a character outside the BMP) is ordinary text.
        Batch(Notification(entityId: "SKU-\ud83d\ude00")),
    };

    [Theory]
    [MemberData(nameof(EachBoundaryValue))]
    public async Task BoundaryValuesPassValidation(string batch)
    {
        var response = await Connector.PostAsync(EventsPath, EventsKey, batch);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.Status);
    }

    private async Task AssertInvalidAsync(string body, params string[] keys)
    {
        var response = await Connector.PostAsync(EventsPath, EventsKey, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.Status);
        Assert.EndsWith("invalid-request.md", response.ProblemType);
        Assert.Equal(keys.Order(), response.InvalidParameters);
    }
}
