using System.Net;

namespace Shop.IntegrationTests;

/// <summary>The catalog API extension: authentication, ids in responses, validation and keyed upserts.</summary>
public sealed class CatalogApiTests(ShopStack shop) : ShopTest(shop)
{
    [Theory]
    [InlineData("")]
    [InlineData("wrong-key")]
    public async Task RequestsWithoutAValidKeyAreRejectedAndChangeNothing(string key)
    {
        using var unauthorized = Api.WithKey(key);
        var slug = NewSlug();
        var before = await Api.CategoryCountAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await unauthorized.TryListProductsAsync()).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await unauthorized.TryListCategoriesAsync()).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await unauthorized.TryUpsertCategoryAsync(slug, "Не должна появиться")).Status);

        Assert.Equal(before, await Api.CategoryCountAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await Api.TryGetCategoryAsync(slug)).Status);
    }

    [Fact]
    public async Task CategoryResponsesCarryIdsAndKeys()
    {
        var parent = await Api.UpsertCategoryAsync(NewSlug(), "Родитель");
        var child = await Api.UpsertCategoryAsync(NewSlug(), "Ребёнок", parent.Slug);

        Assert.True(parent.Created);
        Assert.Equal(parent.Id, child.ParentId);
        Assert.Equal(parent.Slug, child.ParentSlug);
        Assert.Equal(await Api.GetCategoryByIdAsync(child.Id), await Api.GetCategoryAsync(child.Slug));
    }

    [Fact]
    public async Task UpsertKeepsTheSameIdAndUpdatesValues()
    {
        var slug = NewSlug();
        var first = await Api.UpsertCategoryAsync(slug, "Было");
        var second = await Api.UpsertCategoryAsync(slug, "Стало");

        Assert.True(first.Created);
        Assert.False(second.Created);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal("Стало", second.Name);
    }

    [Fact]
    public async Task ProductResponsesCarryIdsAndAreListed()
    {
        var category = await NewCategoryAsync();
        var product = await Api.UpsertProductAsync(NewSku(), new ProductSpec(category.Slug));

        Assert.Equal(category.Id, product.CategoryId);
        Assert.Equal(product.Sku, (await Api.GetProductByIdAsync(product.Id)).Sku);

        var list = await Api.ListProductsAsync();
        Assert.True(list.Total >= 1);
        Assert.All(list.Items, item => Assert.True(item.Id > 0));
    }

    [Fact]
    public async Task InvalidRequestsAreRejectedWithClearStatusCodes()
    {
        var category = await NewCategoryAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await Api.TryUpsertProductAsync("BAD-1", new ProductSpec(category.Slug, Price: 0))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Api.TryUpsertProductAsync("BAD-2", new ProductSpec(category.Slug, Quantity: -1))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Api.TryUpsertProductAsync("BAD-3", new ProductSpec("no-such-category"))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Api.TryUpsertCategoryAsync(NewSlug(), "X", parent: "no-such-parent")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Api.TryUpsertCategoryAsync("Bad_Slug", "X")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Api.TryGetProductAsync("BAD-1")).Status);
    }

    [Fact]
    public async Task ImageUploadRejectsUnsupportedTypesBadImagesAndUnknownProducts()
    {
        var product = await NewProductAsync();

        Assert.Equal(HttpStatusCode.NotFound, await Api.UploadImageAsync("NO-SUCH-SKU", "image/png", [1, 2, 3]));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, await Api.UploadImageAsync(product.Sku, "text/plain", [1, 2, 3]));
        Assert.Equal(HttpStatusCode.BadRequest, await Api.UploadImageAsync(product.Sku, "image/png", [1, 2, 3]));
    }

    [Fact]
    public async Task SkusThatMapToTheSameUrlKeywordAreRejected()
    {
        // AB_1 and AB-1 are different SKUs but would share a URL keyword and a photo file name.
        var suffix = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var spec = new ProductSpec((await NewCategoryAsync()).Slug);

        var first = await Api.TryUpsertProductAsync($"KW_{suffix}", spec);
        var second = await Api.TryUpsertProductAsync($"KW-{suffix}", spec);

        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(HttpStatusCode.Conflict, second.Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Api.TryGetProductAsync($"KW-{suffix}")).Status);
    }

    // ------------------------------------------------------------- additions for the connector (spec 004)

    [Fact]
    public async Task AProductCarriesItsStorefrontLinkPhotosCategoriesAndOrderedCharacteristics()
    {
        var category = await NewCategoryAsync();
        var sku = NewSku();
        var name = "Товар " + sku;
        await Api.UpsertProductAsync(sku, new ProductSpec(category.Slug, Name: name,
            Attributes: new Dictionary<string, string> { ["Яркость"] = "300 кд", ["Вес"] = "1 кг" }));
        Assert.Equal(HttpStatusCode.OK, await Api.UploadImageAsync(sku, "image/jpeg", await File.ReadAllBytesAsync(SampleImage)));

        var product = await Api.GetProductAsync(sku);

        Assert.True(product.Enabled);
        Assert.True(Uri.IsWellFormedUriString(product.Url, UriKind.Absolute), product.Url);
        Assert.Contains(name, await (await Storefront.GetAsync(new Uri(product.Url).PathAndQuery)).Content.ReadAsStringAsync());
        Assert.Equal([product.ImageUrl!], product.ImageUrls);
        Assert.Equal([category.Slug], product.CategorySlugs);
        Assert.Equal(["Вес", "Яркость"], product.AttributeList.Select(a => a.Key));
        Assert.Equal("1 кг", product.AttributeList[0].Value);
    }

    [Fact]
    public async Task ADisabledProductIsLeftOutOfTheEnabledListingButCanStillBeReadByItsSku()
    {
        var before = await Api.ListProductsAsync(enabledOnly: true);
        var allBefore = await Api.ListProductsAsync();
        var kept = await NewProductAsync();
        var disabled = await NewProductAsync();

        await DisableProductAsync(disabled.Sku);

        var after = await Api.ListProductsAsync(enabledOnly: true);
        Assert.Equal(before.Total + 1, after.Total);
        Assert.Equal(allBefore.Total + 2, (await Api.ListProductsAsync()).Total);
        var listed = await AllEnabledSkusAsync();
        Assert.Contains(kept.Sku, listed);
        Assert.DoesNotContain(disabled.Sku, listed);
        Assert.False((await Api.GetProductAsync(disabled.Sku)).Enabled);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1001")]
    [InlineData("ten")]
    public async Task APageSizeOutsideOneToAThousandIsRejected(string limit) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await Api.TryListProductsAsync(limit: limit)).Status);

    [Fact]
    public async Task ThePageSizeIsHonoured()
    {
        await NewProductAsync();
        await NewProductAsync();

        var page = await Api.ListProductsAsync(limit: 1);

        Assert.Single(page.Items);
        Assert.True(page.Total >= 2);
    }

    [Fact]
    public async Task AProductListsAllItsEnabledCategoriesButNotADisabledOne()
    {
        var first = await NewCategoryAsync();
        var second = await NewCategoryAsync();
        var third = await NewCategoryAsync();
        var product = await NewProductAsync(first.Slug);
        await AddProductToCategoryAsync(product.Sku, second.Slug);
        await AddProductToCategoryAsync(product.Sku, third.Slug);

        await DisableCategoryAsync(third.Slug);

        Assert.Equal([first.Slug, second.Slug], (await Api.GetProductAsync(product.Sku)).CategorySlugs);
        Assert.False((await Api.GetCategoryAsync(third.Slug)).Enabled);
    }

    [Fact]
    public async Task TheReadOnlyKeyReadsButEveryWriteWithItIsRefusedAndChangesNothing()
    {
        var product = await NewProductAsync();
        using var readOnly = Api.WithKey(ShopStack.ReadApiKey);

        Assert.True((await readOnly.TryListProductsAsync()).Succeeded);
        Assert.True((await readOnly.TryListCategoriesAsync()).Succeeded);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await readOnly.TryUpsertProductAsync(product.Sku, new ProductSpec(product.CategorySlug!, Price: 1m))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await readOnly.TryUpsertCategoryAsync(NewSlug(), "Не должна появиться")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, await readOnly.UploadImageAsync(product.Sku, "image/jpeg", await File.ReadAllBytesAsync(SampleImage)));

        var unchanged = await Api.GetProductAsync(product.Sku);
        Assert.Equal(product.Price, unchanged.Price);
        Assert.Null(unchanged.ImageUrl);
    }

    [Theory]
    [InlineData(null, "read-key", "SHOP_API_KEY")]
    [InlineData("full-key", null, "SHOP_READ_API_KEY")]
    [InlineData("same-key", "same-key", "must differ")]
    public async Task TheShopRefusesToStartWithoutBothKeysOrWithEqualKeys(string? fullKey, string? readKey, string message)
    {
        var (exitCode, output) = await StartShopWithKeysAsync(fullKey, readKey);

        Assert.NotEqual(0, exitCode);
        Assert.Contains(message, output);
    }

    private async Task<HashSet<string>> AllEnabledSkusAsync()
    {
        var skus = new HashSet<string>();
        for (var page = 1; ; page++)
        {
            var items = (await Api.ListProductsAsync(page, limit: 1000, enabledOnly: true)).Items;
            if (items.Count == 0)
            {
                return skus;
            }
            skus.UnionWith(items.Select(item => item.Sku));
        }
    }
}
