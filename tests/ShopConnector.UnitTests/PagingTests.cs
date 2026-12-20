using ShopConnector.Api;

namespace ShopConnector.UnitTests;

/// <summary>The product listing's page and page size (research R5): defaults, bounds, one error entry per bad parameter.</summary>
public sealed class PagingTests : UnitTest
{
    [Fact]
    public void WithoutParametersTheFirstPageOfAHundredIsRead() =>
        Assert.Equal((1, 100), Values(Paging.Parse(null, null)));

    [Theory]
    [InlineData("3", "1", 3, 1)]
    [InlineData("1", "500", 1, 500)]
    public void ValidValuesAreTakenAsTheyAre(string page, string pageSize, int expectedPage, int expectedPageSize) =>
        Assert.Equal((expectedPage, expectedPageSize), Values(Paging.Parse(page, pageSize)));

    [Theory]
    [InlineData("0", null, "page")]
    [InlineData("-1", null, "page")]
    [InlineData("two", null, "page")]
    [InlineData(null, "0", "pageSize")]
    [InlineData(null, "501", "pageSize")]
    [InlineData(null, "1.5", "pageSize")]
    [InlineData(null, " 5", "pageSize")]
    public void AnInvalidValueIsReportedForItsParameter(string? page, string? pageSize, string parameter)
    {
        var (_, _, errors) = Paging.Parse(page, pageSize);

        Assert.Equal([parameter], errors.Keys);
    }

    [Fact]
    public async Task EveryInvalidParameterIsListedAndTheShopIsNotCalled()
    {
        // The connector points at a closed port: reaching the shop would answer 503, not 400.
        var response = await Connector.GetAsync(ProductsPage(page: "0", pageSize: "501"), Key);

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.Status);
        Assert.Equal([Paging.PageParameter, Paging.PageSizeParameter], response.InvalidParameters);
    }

    private static (int, int) Values((int Page, int PageSize, Dictionary<string, string[]> Errors) parsed)
    {
        Assert.Empty(parsed.Errors);
        return (parsed.Page, parsed.PageSize);
    }
}
