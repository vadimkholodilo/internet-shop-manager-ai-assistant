using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using ShopClient;
using ShopConnector.Application.Events;

namespace ShopConnector.Api;

/// <summary>
/// Every error the connector answers, as RFC 9457 Problem Details (research R3). The type URIs are stable and lead to
/// the error's page in docs/connector/errors/; titles and details are for humans and may change.
/// </summary>
internal static class Problems
{
    public const string TypeBase = "https://github.com/vadimkholodilo/internet-shop-manager-ai-assistant/blob/master/docs/connector/errors/";
    public const string InvalidRequestType = TypeBase + "invalid-request.md";
    public const string UnauthorizedType = TypeBase + "unauthorized.md";
    public const string ForbiddenType = TypeBase + "forbidden.md";
    public const string ProductNotFoundType = TypeBase + "product-not-found.md";
    public const string ShopUnavailableType = TypeBase + "shop-unavailable.md";
    public const string EventStoreUnavailableType = TypeBase + "event-store-unavailable.md";

    /// <summary>Seconds a client should wait before trying again when the shop or the event store is unavailable.</summary>
    public const int RetryAfterSeconds = 5;

    public static IReadOnlyList<string> Types { get; } =
        [InvalidRequestType, UnauthorizedType, ForbiddenType, ProductNotFoundType, ShopUnavailableType, EventStoreUnavailableType];

    public static ValidationProblem InvalidRequest(IDictionary<string, string[]> errors) =>
        TypedResults.ValidationProblem(errors, title: "Invalid request", type: InvalidRequestType);

    public static ProblemHttpResult ProductNotFound(string sku) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "Product not found",
            detail: $"No product with SKU '{sku}' is on sale in the shop.",
            type: ProductNotFoundType,
            extensions: new Dictionary<string, object?> { ["sku"] = sku });

    public static ValueTask WriteUnauthorizedAsync(HttpContext context)
    {
        context.Response.Headers.WWWAuthenticate = "Bearer";
        return WriteAsync(context, StatusCodes.Status401Unauthorized, UnauthorizedType, "Unauthorized",
            "Send the connector's API key as a bearer token.");
    }

    /// <param name="scope">The scope the operation needs, named in the problem.</param>
    public static ValueTask WriteForbiddenAsync(HttpContext context, string? scope) =>
        WriteAsync(context, StatusCodes.Status403Forbidden, ForbiddenType, "Forbidden",
            scope is null ? "The key does not allow this operation." : $"The key does not hold the scope {scope}, which this operation needs.",
            scope is null ? null : new Dictionary<string, object?> { ["scope"] = scope });

    public static ValueTask WriteShopUnavailableAsync(HttpContext context)
    {
        context.Response.Headers.RetryAfter = RetryAfterSeconds.ToString();
        return WriteAsync(context, StatusCodes.Status503ServiceUnavailable, ShopUnavailableType, "Shop unavailable",
            "The shop did not answer in time or refused the connector. Nothing was read; try again later.");
    }

    public static ValueTask WriteEventStoreUnavailableAsync(HttpContext context)
    {
        context.Response.Headers.RetryAfter = RetryAfterSeconds.ToString();
        return WriteAsync(context, StatusCodes.Status503ServiceUnavailable, EventStoreUnavailableType, "Event store unavailable",
            "The connector cannot store notifications now. Nothing was stored; send the same batch again later.");
    }

    /// <summary>No type and no details: internals never reach a consumer.</summary>
    public static ValueTask WriteUnexpectedAsync(HttpContext context) =>
        WriteAsync(context, StatusCodes.Status500InternalServerError, null, "Unexpected error", null);

    /// <summary>Applied to every problem the connector writes: the request path as instance, and one log entry per failed request (research R12).</summary>
    public static void Customize(ProblemDetailsContext context)
    {
        var problem = context.ProblemDetails;
        problem.Instance ??= context.HttpContext.Request.Path;
        if (problem.Status == StatusCodes.Status500InternalServerError)
        {
            // The framework's default type for a 500 points to the HTTP specification; the contract has none.
            problem.Type = null;
        }

        var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ShopConnector.Problems");
        logger.Log(problem.Status >= 500 ? LogLevel.Warning : LogLevel.Information,
            "Request failed with {Status} {ProblemType}", problem.Status, problem.Type ?? "(none)");
    }

    private static async ValueTask WriteAsync(
        HttpContext context, int status, string? type, string title, string? detail, IDictionary<string, object?>? extensions = null)
    {
        context.Response.StatusCode = status;
        var problem = new ProblemDetails { Status = status, Type = type, Title = title, Detail = detail };
        foreach (var (name, value) in extensions ?? new Dictionary<string, object?>())
        {
            problem.Extensions[name] = value;
        }
        await context.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = problem,
        });
    }
}

/// <summary>
/// Turns failures into problems: an unavailable shop into shop-unavailable, an unavailable event store into
/// event-store-unavailable, anything else into a bare 500.
/// </summary>
internal sealed class ExceptionHandler(ILogger<ExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is ShopUnavailableException)
        {
            logger.LogWarning("The shop is unavailable: {Reason}", exception.Message);
            await Problems.WriteShopUnavailableAsync(httpContext);
        }
        else if (exception is EventStoreUnavailableException)
        {
            logger.LogWarning("The event store is unavailable: {Reason}", exception.InnerException?.GetBaseException().Message ?? exception.Message);
            await Problems.WriteEventStoreUnavailableAsync(httpContext);
        }
        else
        {
            logger.LogError(exception, "Unexpected failure");
            await Problems.WriteUnexpectedAsync(httpContext);
        }
        return true;
    }
}
