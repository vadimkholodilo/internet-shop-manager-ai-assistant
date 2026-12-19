using ShopClient;

namespace Shop.IntegrationTests;

/// <summary>
/// The shared shop client used on its own, through the factory and the contracts, against the real shop. This is how
/// a consumer other than the loader uses the library; the loader's reporting is covered by <see cref="LoaderTests"/>.
/// </summary>
public sealed class ShopClientTests(ShopStack shop) : ShopTest(shop)
{
    [Fact]
    public async Task CategoriesProductsAndPhotosAreUpsertedThroughTheContract()
    {
        using var client = NewClient();
        var slug = NewSlug();
        var sku = NewSku();
        await client.WaitUntilReadyAsync(TimeSpan.FromSeconds(60));

        var category = await client.UpsertCategoryAsync(new CatalogCategory(slug, "Для проверок", null));
        var created = await client.UpsertProductAsync(Product(sku, slug, price: 100m));
        var updated = await client.UpsertProductAsync(Product(sku, slug, price: 250m));
        await client.UploadImageAsync(sku, SampleImage);

        Assert.True(category.Created);
        Assert.True(created.Created);
        Assert.False(updated.Created);
        Assert.Equal(created.Id, updated.Id);
        var stored = await Api.GetProductAsync(sku);
        Assert.Equal(250m, stored.Price);
        Assert.NotNull(stored.ImageUrl);
    }

    [Fact]
    public async Task ARecordTheShopRejectsIsReportedAsACatalogException()
    {
        using var client = NewClient();

        await Assert.ThrowsAsync<CatalogException>(() => client.UpsertProductAsync(Product(NewSku(), "no-such-category", price: 100m)));
    }

    [Fact]
    public async Task SimultaneousWritesOfOneNewProductCreateItOnce()
    {
        // What a retry sent while the first request is still running looks like to the shop.
        var slug = NewSlug();
        var sku = NewSku();
        using (var setup = NewClient())
        {
            await setup.UpsertCategoryAsync(new CatalogCategory(slug, "Для проверок", null));
        }
        var before = await Api.ProductCountAsync();

        var clients = Enumerable.Range(0, 6).Select(_ => NewClient()).ToList();
        try
        {
            var results = await Task.WhenAll(clients.Select(client => client.UpsertProductAsync(Product(sku, slug, price: 100m))));

            Assert.Single(results.Select(result => result.Id).Distinct());
            Assert.Equal(1, results.Count(result => result.Created));
            Assert.Equal(before + 1, await Api.ProductCountAsync());
        }
        finally
        {
            clients.ForEach(client => client.Dispose());
        }
    }

    // ------------------------------------------------------------------------------- reading (spec 004)

    [Fact]
    public async Task AProductReadsBackWithEveryFieldTheShopHas()
    {
        var category = await NewCategoryAsync();
        var sku = NewSku();
        await Api.UpsertProductAsync(sku, new ProductSpec(category.Slug, Name: "Наушники", Brand: "Xiaomi", Description: "Беспроводные",
            Price: 4990.5m, Quantity: 0, Attributes: new Dictionary<string, string> { ["Время работы"] = "42 ч" }));
        Assert.Equal(System.Net.HttpStatusCode.OK, await Api.UploadImageAsync(sku, "image/jpeg", await File.ReadAllBytesAsync(SampleImage)));
        using var client = NewReadingClient();

        var product = await client.GetProductAsync(sku);

        Assert.NotNull(product);
        Assert.Equal((sku, "Наушники", "Xiaomi", "Беспроводные", 4990.5m, 0), (product.Sku, product.Name, product.Brand, product.Description, product.Price, product.Quantity));
        Assert.Equal([category.Slug], product.Categories);
        Assert.Equal([new ProductAttribute("Время работы", "42 ч")], product.Attributes);
        Assert.True(product.Url.IsAbsoluteUri);
        Assert.Single(product.Images);
        Assert.True(product.Images[0].IsAbsoluteUri);
    }

    [Fact]
    public async Task ACategoryWithoutASlugIsLeftOutWithAWarningAndItsSubcategoryBecomesTopLevel()
    {
        var parent = await Api.UpsertCategoryAsync(NewSlug(), "Без ключевого слова " + NewSlug());
        var child = await Api.UpsertCategoryAsync(NewSlug(), "Дочерняя", parent.Slug);
        await RemoveTopLevelCategoryKeywordAsync(parent.Slug);
        var logger = new RecordingLogger();
        using var client = NewReadingClient(logger);

        var categories = await client.ListCategoriesAsync();

        Assert.DoesNotContain(categories, category => category.Name == parent.Name || category.Slug == "");
        Assert.Contains(new CategoryView(child.Slug, "Дочерняя", null), categories);
        Assert.Contains(logger.Entries, entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Warning && entry.Message.Contains(parent.Name));
    }

    [Fact]
    public async Task UnknownAndDisabledProductsReadAsNull()
    {
        var disabled = await NewProductAsync();
        await DisableProductAsync(disabled.Sku);
        using var client = NewReadingClient();

        Assert.Null(await client.GetProductAsync(disabled.Sku));
        Assert.Null(await client.GetProductAsync("NO-SUCH-" + NewSku()));
    }

    [Fact]
    public async Task PagingReturnsEveryProductOnSaleOnceInTheOrderTheyWereAdded()
    {
        // The shop is shared with other tests: start from the page where the new products begin, and count the growth.
        using var client = NewReadingClient();
        const int pageSize = 2;
        var before = (await client.ListProductsAsync(1, pageSize)).Total;
        var category = (await NewCategoryAsync()).Slug;
        var created = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            created.Add((await NewProductAsync(category)).Sku);
        }
        await DisableProductAsync(created[1]);

        var seen = new List<string>();
        ProductPage page;
        for (var number = before / pageSize + 1; (page = await client.ListProductsAsync(number, pageSize)).Items.Count > 0; number++)
        {
            Assert.Equal(before + 3, page.Total);
            seen.AddRange(page.Items.Select(item => item.Sku).Where(created.Contains));
        }

        Assert.Equal([created[0], created[2], created[3]], seen);
    }

    private static CatalogProduct Product(string sku, string category, decimal price) =>
        new(sku, "Товар", category, "Бренд", "Описание", new Dictionary<string, string>(), price, 1);
}
