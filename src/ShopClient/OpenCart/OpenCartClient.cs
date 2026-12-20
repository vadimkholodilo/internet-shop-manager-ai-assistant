using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;


namespace ShopClient.OpenCart;

/// <summary>
/// The only class that knows about OpenCart. It talks to the catalog API extension
/// (specs/001-test-shop/contracts/catalog-endpoint.md) and never to the shop's database.
/// </summary>
internal sealed partial class OpenCartClient : ICatalogLoadingClient, ICatalogReadingClient
{
    private static readonly TimeSpan PauseBetweenReadinessChecks = TimeSpan.FromSeconds(3);

    private readonly HttpClient http;
    private readonly ShopConnection connection;
    private readonly ILogger logger;

    public OpenCartClient(ShopConnection connection, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(connection);

        this.connection = connection;
        this.logger = logger ?? NullLogger.Instance;
        // A long-lived client (the connector keeps one for its whole run) would otherwise keep its connections forever
        // and never notice the shop's host name moving to another address.
        http = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) })
        {
            BaseAddress = new Uri(connection.Url.ToString().TrimEnd('/') + "/"),
            Timeout = connection.RequestTimeout,
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", connection.ApiKey);
    }

    // Readiness has its own loop, not HttpRetry: it is bounded by a deadline, not by a number of attempts, and it also
    // waits through the whole start-up of a shop (any answer other than 401 means "not yet").
    public async Task WaitUntilReadyAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);

        var clock = Stopwatch.StartNew();
        string lastProblem = "not tried yet";

        for (var attemptNumber = 0; ; attemptNumber++)
        {
            // A zero timeout still gets one attempt.
            var remaining = timeout - clock.Elapsed;
            if (attemptNumber > 0 && remaining <= TimeSpan.Zero)
            {
                throw new ShopUnavailableException(
                    $"The shop did not become ready at {http.BaseAddress} within {timeout.TotalSeconds:0.##}s ({lastProblem}).");
            }

            // One attempt never outlives the overall timeout, even when the shop accepts the connection and then hangs.
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attempt.CancelAfter(remaining > TimeSpan.Zero ? TimeSpan.FromTicks(Math.Min(remaining.Ticks, connection.RequestTimeout.Ticks)) : connection.RequestTimeout);
            try
            {
                using var response = await http.GetAsync("catalog-api/categories", attempt.Token);
                if (response.IsSuccessStatusCode)
                {
                    return;
                }
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    throw RejectedKey(response);
                }
                lastProblem = $"HTTP {(int)response.StatusCode}";
            }
            catch (HttpRequestException e)
            {
                lastProblem = e.Message;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                lastProblem = "request timed out";
            }

            var left = timeout - clock.Elapsed;
            await Task.Delay(TimeSpan.FromTicks(Math.Clamp(left.Ticks, 0, PauseBetweenReadinessChecks.Ticks)), cancellationToken);
        }
    }

    public async Task<UpsertResult> UpsertCategoryAsync(CatalogCategory category, CancellationToken cancellationToken = default)
    {
        ArgumentChecks.Category(category);

        return await PutJsonAsync($"catalog-api/categories/{Uri.EscapeDataString(category.Slug)}",
            new CategoryRequest(category.Name, category.Parent), OpenCartJsonContext.Default.CategoryRequest, cancellationToken);
    }

    public async Task<UpsertResult> UpsertProductAsync(CatalogProduct product, CancellationToken cancellationToken = default)
    {
        ArgumentChecks.Product(product);

        return await PutJsonAsync($"catalog-api/products/{Uri.EscapeDataString(product.Sku)}",
            new ProductRequest(product.Name, product.Category, product.Brand, product.Description,
                product.Attributes, product.Price, product.Quantity),
            OpenCartJsonContext.Default.ProductRequest, cancellationToken);
    }

    public async Task UploadImageAsync(string sku, string imagePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sku);
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);

        var contentType = Path.GetExtension(imagePath).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            var other => throw new CatalogException($"unsupported image type: {other}"),
        };

        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(imagePath, cancellationToken);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A missing or unreadable file belongs to this one product, like a rejected image does.
            throw new CatalogException($"cannot read the image {imagePath}: {e.Message}", innerException: e);
        }

        var (response, attempts) = await HttpRetry.SendAsync(http, connection, () => new HttpRequestMessage(HttpMethod.Put, $"catalog-api/products/{Uri.EscapeDataString(sku)}/image")
        {
            Content = new ByteArrayContent(bytes) { Headers = { ContentType = new MediaTypeHeaderValue(contentType) } },
        }, cancellationToken);
        using (response)
        {
            await EnsureSuccessAsync(response, attempts, cancellationToken);
        }
    }

    // ----------------------------------------------------------------------------------- reading (spec 004)

    public async Task<IReadOnlyList<CategoryView>> ListCategoriesAsync(CancellationToken cancellationToken = default)
    {
        // The extension pages categories by 50; read pages until every category it counted has been seen.
        var categories = new List<CategoryView>();
        var seen = 0;
        for (var page = 1; ; page++)
        {
            var list = await GetJsonAsync($"catalog-api/categories?page={page}", OpenCartJsonContext.Default.CategoryListResponse, cancellationToken)
                ?? throw Unexpected("an empty category list");
            var items = list.Items ?? [];
            seen += items.Count;
            foreach (var item in items.Where(item => item.Enabled))
            {
                // The slug is the category's key for readers; without one (no SEO keyword, set in the admin area) there is
                // nothing to name it by. Its subcategories stay, as top-level ones: the shop also sends no parent slug.
                if (string.IsNullOrEmpty(item.Slug))
                {
                    LogCategoryWithoutSlug(logger, item.Name);
                    continue;
                }
                categories.Add(ToView(item));
            }
            if (items.Count == 0 || seen >= list.Total)
            {
                return categories;
            }
        }
    }

    public async Task<ProductPage> ListProductsAsync(int page, int pageSize, CancellationToken cancellationToken = default)
    {
        ArgumentChecks.Page(page, pageSize);

        var list = await GetJsonAsync($"catalog-api/products?page={page}&limit={pageSize}&enabled_only=1",
            OpenCartJsonContext.Default.ProductListResponse, cancellationToken) ?? throw Unexpected("an empty product list");

        return new ProductPage([.. (list.Items ?? []).Select(ToView)], list.Total);
    }

    public async Task<ProductView?> GetProductAsync(string sku, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sku);

        var product = await GetJsonAsync($"catalog-api/products/{Uri.EscapeDataString(sku)}",
            OpenCartJsonContext.Default.ProductResponse, cancellationToken, notFoundError: "Product not found");

        // A disabled product is not on sale: to a reader it does not exist.
        return product is { Enabled: true } ? ToView(product) : null;
    }

    /// <summary>
    /// A read with the library's retries. Any failure is <see cref="ShopUnavailableException"/>: a reader cannot do
    /// anything about one record, and must never take a failed read for an answer.
    /// </summary>
    /// <param name="notFoundError">
    /// The extension's error text for a missing item: a 404 carrying exactly it is null. Any other 404 (a wrong shop address,
    /// a proxy, a web server that refused the path) is a failed read, never "does not exist".
    /// </param>
    private async Task<T?> GetJsonAsync<T>(
        string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken,
        string? notFoundError = null) where T : class
    {
        var (response, attempts) = await HttpRetry.SendAsync(http, connection, () => new HttpRequestMessage(HttpMethod.Get, path), cancellationToken);
        using var _ = response;
        if (notFoundError is not null && response.StatusCode == HttpStatusCode.NotFound
            && await ErrorTextAsync(response, cancellationToken) == notFoundError)
        {
            return null;
        }
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw RejectedKey(response);
        }
        if (!response.IsSuccessStatusCode)
        {
            throw new ShopUnavailableException(
                $"The shop could not answer a catalog read (HTTP {(int)response.StatusCode}){HttpRetry.Attempts(attempts)}.", response.StatusCode);
        }

        try
        {
            return await response.Content.ReadFromJsonAsync(typeInfo, cancellationToken);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            throw new ShopUnavailableException("The shop answered a catalog read with something that is not valid JSON.", response.StatusCode, e);
        }
    }

    private static ShopUnavailableException Unexpected(string what) => new($"The shop answered a catalog read with {what}.");

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "The shop's category \"{CategoryName}\" has no SEO keyword in the shop's language, so readers do not see it until a manager sets one.")]
    private static partial void LogCategoryWithoutSlug(ILogger logger, string? categoryName);

    private static CategoryView ToView(CategoryResponse category) =>
        new(category.Slug!, category.Name ?? "", string.IsNullOrEmpty(category.ParentSlug) ? null : category.ParentSlug);

    private static ProductView ToView(ProductResponse product) => new(
        product.Sku ?? "",
        product.Name ?? "",
        product.Brand ?? "",
        product.CategorySlugs ?? [],
        product.Description ?? "",
        [.. (product.AttributeList ?? []).Select(a => new ProductAttribute(a.Name ?? "", a.Value ?? ""))],
        product.Price,
        product.Quantity,
        AbsoluteUri(product.Url),
        [.. (product.ImageUrls ?? []).Select(AbsoluteUri)]);

    private static Uri AbsoluteUri(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) ? uri : throw Unexpected($"a link that is not absolute (\"{text}\")");

    // ----------------------------------------------------------------------------------------- plumbing

    private async Task<UpsertResult> PutJsonAsync<T>(
        string path, T body, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken)
    {
        var (response, attempts) = await HttpRetry.SendAsync(http, connection, () => new HttpRequestMessage(HttpMethod.Put, path)
        {
            Content = JsonContent.Create(body, typeInfo),
        }, cancellationToken);
        using var _ = response;
        await EnsureSuccessAsync(response, attempts, cancellationToken);

        ItemResponse? item;
        try
        {
            item = await response.Content.ReadFromJsonAsync(OpenCartJsonContext.Default.ItemResponse, cancellationToken);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            // NotSupportedException: the answer is not JSON at all, for example an HTML page from a proxy.
            throw new CatalogException("the shop returned a response that is not valid JSON", response.StatusCode, e);
        }

        return item is null
            ? throw new CatalogException("the shop returned an empty response", response.StatusCode)
            : new UpsertResult(item.Id, item.Created ?? false);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, int attempts, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw RejectedKey(response);
        }
        if (HttpRetry.IsShopUnavailable(response.StatusCode))
        {
            // The shop, or the proxy in front of it, says it cannot serve anyone right now; this is not about the record.
            throw new ShopUnavailableException(
                $"The shop is not available (HTTP {(int)response.StatusCode}){HttpRetry.Attempts(attempts)}.", response.StatusCode);
        }

        var message = $"HTTP {(int)response.StatusCode}";
        var error = await ErrorTextAsync(response, cancellationToken);
        if (!string.IsNullOrEmpty(error))
        {
            message += $": {Truncate(error)}";
        }

        throw new CatalogException(message + HttpRetry.Attempts(attempts), response.StatusCode);
    }

    /// <summary>The extension's <c>{"error": "..."}</c> text, or null when the body is not such a document.</summary>
    private static async Task<string?> ErrorTextAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return (await response.Content.ReadFromJsonAsync(OpenCartJsonContext.Default.ErrorResponse, cancellationToken))?.Error;
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    private static ShopUnavailableException RejectedKey(HttpResponseMessage response) =>
        new("The shop rejected the API key (401).", response.StatusCode);

    private static string Truncate(string text) => text.Length <= 500 ? text : text[..500] + "…";

    public void Dispose() => http.Dispose();
}
