using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using ShopConnector.Api.Authentication;
using ShopConnector.Api.Contract;
using ShopConnector.Application.Events;

namespace ShopConnector.Api;

/// <summary>
/// Change notifications over HTTP (spec 005): parse the batch, run the use case, map the result. Every problem in a
/// batch is reported at once, by position, and an invalid batch stores nothing (FR-002, FR-003).
/// </summary>
internal static partial class EventEndpoints
{
    /// <summary>100 notifications of the largest allowed size fit (research R13).</summary>
    public const int MaxBodyBytes = 256 * 1024;

    private const string BodyKey = "body";
    private const string EventsKey = "events";

    public static void Map(RouteGroupBuilder v1) =>
        v1.MapPost("/events", PostAsync)
            .RequireAuthorization(Scopes.EventsWrite)
            .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
            .Accepts<ChangeBatch>("application/json")
            .WithTags("Events")
            .WithName("PostEvents")
            .WithSummary("Report that catalog entities changed or were deleted; they are stored and published to consumers.")
            .WithDescription("Identifiers only: consumers re-read the entities. Repeating a batch is safe: event ids already stored count as repeats. On 503, retry the same batch after Retry-After. Needs a key with scope events:write.")
            .Produces<ChangeBatchResult>(StatusCodes.Status202Accepted)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

    private static async Task<IResult> PostAsync(HttpContext context, AcceptCatalogChanges acceptChanges, CancellationToken cancellationToken)
    {
        ChangeBatch? batch;
        try
        {
            batch = await context.Request.ReadFromJsonAsync(ConnectorJsonContext.Default.ChangeBatch, cancellationToken);
        }
        catch (JsonException e)
        {
            return Problems.InvalidRequest(Errors([new ChangeError(null, null, BodyProblem(e))]));
        }
        catch (InvalidOperationException)
        {
            // Not sent as JSON.
            return Problems.InvalidRequest(Errors([new ChangeError(null, null, "Send the batch as application/json.")]));
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            // Over the body limit: the server limit's plain answer, as the contract says (no problem body guaranteed).
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
        catch (BadHttpRequestException)
        {
            // The body ended early or broke off.
            return Problems.InvalidRequest(Errors([new ChangeError(null, null, "The body could not be read completely.")]));
        }

        var (changes, errors) = Parse(batch);
        if (batch?.Events is not null)
        {
            // The shared rules too, over whatever could be read, so every problem is reported at once.
            errors.AddRange(AcceptCatalogChanges.Validate(changes));
        }
        if (errors.Count > 0)
        {
            return Problems.InvalidRequest(Errors(errors));
        }

        var result = await acceptChanges.HandleAsync([.. changes.OfType<CatalogChange>()], cancellationToken);
        return result.IsValid
            ? TypedResults.Accepted((string?)null, new ChangeBatchResult(result.Stored, result.Repeats))
            : Problems.InvalidRequest(Errors(result.Errors));
    }

    /// <summary>
    /// The batch as changes, one per position (null where a notification could not be read), and every problem found
    /// reading it. The use case checks the rules shared by all adapters.
    /// </summary>
    private static (List<CatalogChange?> Changes, List<ChangeError> Errors) Parse(ChangeBatch? batch)
    {
        var changes = new List<CatalogChange?>();
        var errors = new List<ChangeError>();
        if (batch?.Events is null)
        {
            errors.Add(batch is null
                ? new ChangeError(null, null, "Send a JSON object with an events array.")
                : new ChangeError(null, EventsKey, "Required: an array of 1 to 100 notifications."));
            return (changes, errors);
        }

        for (var index = 0; index < batch.Events.Count; index++)
        {
            var notification = batch.Events[index];
            if (notification is null)
            {
                errors.Add(new ChangeError(index, null, "Must be an object."));
                changes.Add(null);
                continue;
            }

            var before = errors.Count;
            var eventId = Required(notification.EventId, index, "eventId", errors);
            var entityId = Required(notification.EntityId, index, "entityId", errors);
            var entityType = notification.EntityType switch
            {
                "product" => CatalogEntityType.Product,
                "category" => CatalogEntityType.Category,
                _ => Invalid<CatalogEntityType>(index, "entityType", "Must be \"product\" or \"category\".", errors),
            };
            var change = notification.Change switch
            {
                "changed" => CatalogChangeKind.Changed,
                "deleted" => CatalogChangeKind.Deleted,
                _ => Invalid<CatalogChangeKind>(index, "change", "Must be \"changed\" or \"deleted\".", errors),
            };
            var occurredAt = ParseTime(notification.OccurredAt, index, errors);
            changes.Add(errors.Count == before ? new CatalogChange(eventId!, entityType, entityId!, change, occurredAt) : null);
        }
        return (changes, errors);
    }

    private static string? Required(string? value, int index, string field, List<ChangeError> errors)
    {
        if (value is null)
        {
            errors.Add(new ChangeError(index, field, "Required."));
        }
        return value;
    }

    private static T Invalid<T>(int index, string field, string message, List<ChangeError> errors) where T : struct
    {
        errors.Add(new ChangeError(index, field, message));
        return default;
    }

    // A time without a zone is refused: parsing it would silently assume the server's zone (research R13).
    private static DateTimeOffset ParseTime(string? text, int index, List<ChangeError> errors)
    {
        const string message = "Must be an ISO 8601 timestamp with \"Z\" or an offset, for example 2026-12-20T10:15:00+03:00.";
        if (text is not null && WithZone().IsMatch(text)
            && DateTimeOffset.TryParseExact(Normalized(text), "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            return time.ToUniversalTime();
        }
        errors.Add(new ChangeError(index, "occurredAt", text is null ? "Required." : message));
        return default;
    }

    // RFC 3339 allows a lower-case "t" and "z" and any number of fraction digits; .NET parses only "T", "Z" and up to
    // 7 digits (100 ns), so the text is upper-cased and the fraction cut to 7 digits first.
    private static string Normalized(string text)
    {
        var upper = text.ToUpperInvariant();
        var fraction = LongFraction().Match(upper);
        return fraction.Success ? upper.Remove(fraction.Index + 8, fraction.Length - 8) : upper;
    }

    private static string BodyProblem(JsonException e) =>
        e.Message.Contains("could not be mapped", StringComparison.Ordinal) || e.Message.Contains("unmapped", StringComparison.OrdinalIgnoreCase)
            ? $"Unknown property at {e.Path}. Only events and the five notification fields are accepted."
            : $"Not valid JSON for a batch{(e.Path is null ? "" : $" (at {e.Path})")}.";

    /// <summary>The problem's errors, keyed events[i].field, events[i], events or body; messages of one key are kept together.</summary>
    private static Dictionary<string, string[]> Errors(IEnumerable<ChangeError> errors) => errors
        .GroupBy(error => error switch
        {
            { Index: { } i, Field: { } field } => $"{EventsKey}[{i}].{field}",
            { Index: { } i } => $"{EventsKey}[{i}]",
            { Field: { } field } => field,
            _ => BodyKey,
        })
        .ToDictionary(group => group.Key, group => group.Select(error => error.Message).ToArray());

    [GeneratedRegex(@"(Z|z|[+-]\d{2}:\d{2})$")]
    private static partial Regex WithZone();

    // The seconds' fraction when it has more than 7 digits, with its dot.
    [GeneratedRegex(@"\.\d{8,}(?=(Z|[+-]\d{2}:\d{2})$)")]
    private static partial Regex LongFraction();
}
