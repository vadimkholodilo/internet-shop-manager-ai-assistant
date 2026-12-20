using System.Net;

namespace Shop.IntegrationTests;

/// <summary>User Story 1: a consumer reads all categories and pages through every product on sale, shop-neutrally.</summary>
public sealed class CatalogListingTests(ShopStack shop) : ShopTest(shop)
{
    private const int PageSize = 2;

    [Fact]
    public async Task PagingReturnsEveryProductOnSaleOnceInTheOrderTheyWereAddedAndThenAnEmptyPage()
    {
        // The shop is shared with other tests: start from the page where the new products begin, and count the growth.
        var before = await TotalAsync();
        var category = (await NewCategoryAsync()).Slug;
        var created = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            created.Add((await Api.UpsertProductAsync(NewSku(), new ProductSpec(category, Quantity: i == 3 ? 0 : 5))).Sku);
        }
        await DisableProductAsync(created[1]);

        var read = await Connector.ReadPagesAsync(PageSize, FirstNewPage(before));

        // The disabled product is left out; the out-of-stock one (the last) is still on sale.
        Assert.Equal([created[0], created[2], created[3]], read.Select(p => p.Sku).Where(created.Contains));
        var afterEnd = (await Connector.ListProductsAsync(LastPage(before + 3) + 1, PageSize)).Value!;
        Assert.Empty(afterEnd.Items);
        Assert.Equal(before + 3, afterEnd.Total);
    }

    [Fact]
    public async Task AProductAddedBetweenTwoPagesComesOnALaterPageAndNothingRepeats()
    {
        var before = await TotalAsync();
        var category = (await NewCategoryAsync()).Slug;
        var first = (await NewProductAsync(category)).Sku;
        var second = (await NewProductAsync(category)).Sku;
        var start = FirstNewPage(before);
        var firstPage = (await Connector.ListProductsAsync(start, PageSize)).Value!;

        var added = (await NewProductAsync(category)).Sku;
        var rest = await Connector.ReadPagesAsync(PageSize, start + 1);

        var skus = firstPage.Items.Concat(rest).Select(p => p.Sku).ToList();
        Assert.Equal([first, second, added], skus.Where(new[] { first, second, added }.Contains));
        Assert.Equal(skus.Count, skus.Distinct().Count());
    }

    [Fact]
    public async Task AnUnchangedCatalogReadsTheSameTwice()
    {
        var before = await TotalAsync();
        await NewProductAsync();
        await NewProductAsync();

        var once = await Connector.ListProductsAsync(FirstNewPage(before), PageSize);
        var twice = await Connector.ListProductsAsync(FirstNewPage(before), PageSize);

        Assert.Equal(HttpStatusCode.OK, once.Status);
        Assert.Equal(once.Body, twice.Body);
    }

    [Fact]
    public async Task ProductLinksAndPhotosAreAbsolute()
    {
        var product = await NewProductAsync();
        Assert.Equal(HttpStatusCode.OK, await Api.UploadImageAsync(product.Sku, "image/jpeg", await File.ReadAllBytesAsync(SampleImage)));

        var read = (await Connector.GetProductAsync(product.Sku)).Value!;

        Assert.True(Uri.IsWellFormedUriString(read.Url, UriKind.Absolute), read.Url);
        Assert.NotEmpty(read.Images);
        Assert.All(read.Images, image => Assert.True(Uri.IsWellFormedUriString(image, UriKind.Absolute), image));
    }

    [Fact]
    public async Task CategoriesComeWithTheirParentAndWithoutDisabledOnes()
    {
        var parent = await NewCategoryAsync();
        var child = await Api.UpsertCategoryAsync(NewSlug(), "Дочерняя", parent.Slug);
        var disabled = await NewCategoryAsync();
        await DisableCategoryAsync(disabled.Slug);

        var categories = await Connector.ListCategoriesAsync();

        Assert.Contains(new ConnectorCategory(parent.Slug, parent.Name, null), categories);
        Assert.Contains(new ConnectorCategory(child.Slug, "Дочерняя", parent.Slug), categories);
        Assert.DoesNotContain(categories, c => c.Slug == disabled.Slug);
    }

    private async Task<int> TotalAsync() => (await Connector.ListProductsAsync(1, PageSize)).Value!.Total;

    /// <summary>The page holding the product right after the first <paramref name="existing"/> ones.</summary>
    private static int FirstNewPage(int existing) => existing / PageSize + 1;

    private static int LastPage(int total) => (total + PageSize - 1) / PageSize;
}
