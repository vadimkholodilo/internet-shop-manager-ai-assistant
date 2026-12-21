using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShopClient;
using ShopConnector.Api;

namespace ShopConnector.UnitTests;

/// <summary>User Story 3: every error is a Problem Details document whose type leads to an existing page (SC-005).</summary>
public sealed class ProblemTests : UnitTest
{
    public static TheoryData<string, string?, string?, HttpStatusCode> EachKindOfProblem => new()
    {
        { ProductsPage(pageSize: "0"), Key, null, HttpStatusCode.BadRequest },
        { CategoriesPath, null, null, HttpStatusCode.Unauthorized },
        { CategoriesPath, EventsKey, null, HttpStatusCode.Forbidden },
        { CategoriesPath, Key, null, HttpStatusCode.ServiceUnavailable },
        { EventsPath, EventsKey, Batch(Notification()), HttpStatusCode.ServiceUnavailable },
    };

    /// <param name="body">Posted when given; otherwise the path is read.</param>
    [Theory]
    [MemberData(nameof(EachKindOfProblem))]
    public async Task AProblemHasTheStandardFieldsAndATypeWithAPage(string path, string? key, string? body, HttpStatusCode status)
    {
        var response = body is null ? await Connector.GetAsync(path, key) : await Connector.PostAsync(path, key, body);

        Assert.Equal(status, response.Status);
        Assert.Equal("application/problem+json", response.ContentType);
        Assert.Equal((int)status, response.ProblemStatus);
        Assert.False(string.IsNullOrEmpty(response.ProblemTitle));
        Assert.Equal(path.Split('?')[0], response.ProblemInstance);
        // The same id is on the request's log lines; that side is checked by hand (quickstart step 11, research R12).
        Assert.False(string.IsNullOrEmpty(response.TraceId));
        Assert.NotNull(response.ProblemType);
        Assert.True(File.Exists(PageOf(response.ProblemType)), response.ProblemType);
    }

    [Fact]
    public void EveryProblemTypeHasItsPage() =>
        Assert.All(Problems.Types, type => Assert.True(File.Exists(PageOf(type)), type));

    [Fact]
    public async Task AnUnexpectedFailureIsABare500WithoutInternalDetails()
    {
        // A bug in the connector, not the shop's behaviour: the reading client is replaced by one that throws.
        var broken = Start(ValidSettings(), services => services.Replace(ServiceDescriptor.Singleton<ICatalogReadingClient>(new BrokenClient())));

        var response = await broken.GetAsync(CategoriesPath, Key);

        Assert.Equal(HttpStatusCode.InternalServerError, response.Status);
        Assert.Equal("application/problem+json", response.ContentType);
        Assert.Null(response.ProblemType);
        Assert.DoesNotContain(BrokenClient.Secret, response.Text);
        Assert.DoesNotContain(nameof(BrokenClient), response.Text);
    }

    /// <summary>The file in docs/connector/errors/ a type URI points to.</summary>
    private static string PageOf(string type)
    {
        Assert.StartsWith(Problems.TypeBase, type);
        return Path.Combine(Repository.Root, "docs", "connector", "errors", type[Problems.TypeBase.Length..]);
    }

    private sealed class BrokenClient : ICatalogReadingClient
    {
        public const string Secret = "internal detail that must not leak";

        public Task WaitUntilReadyAsync(TimeSpan timeout, CancellationToken cancellationToken = default) => throw new InvalidOperationException(Secret);

        public Task<IReadOnlyList<CategoryView>> ListCategoriesAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException(Secret);

        public Task<ShopClient.ProductPage> ListProductsAsync(int page, int pageSize, CancellationToken cancellationToken = default) => throw new InvalidOperationException(Secret);

        public Task<ProductView?> GetProductAsync(string sku, CancellationToken cancellationToken = default) => throw new InvalidOperationException(Secret);

        public void Dispose()
        {
        }
    }
}
