using System.Net;

namespace Shop.IntegrationTests;

/// <summary>User Story 2: one product read from the shop now, before the assistant quotes it.</summary>
public sealed class ProductReadTests(ShopStack shop) : ShopTest(shop)
{
    [Fact]
    public async Task AChangedPriceIsReturnedOnTheVeryNextRead()
    {
        var product = await NewProductAsync();
        await Connector.GetProductAsync(product.Sku);

        await Api.UpsertProductAsync(product.Sku, new ProductSpec(product.CategorySlug!, Price: 4990.5m));

        var read = await Connector.GetProductAsync(product.Sku);
        Assert.Equal(HttpStatusCode.OK, read.Status);
        Assert.Equal(("4990.50", "RUB"), (read.Value!.PriceAmount, read.Value.Currency));
    }

    [Fact]
    public async Task UnknownAndDisabledProductsAreNotFoundAndNamed()
    {
        var disabled = await NewProductAsync();
        await DisableProductAsync(disabled.Sku);
        var unknown = "NO-SUCH-" + NewSku();

        foreach (var sku in new[] { unknown, disabled.Sku })
        {
            var read = await Connector.GetProductAsync(sku);
            Assert.Equal(HttpStatusCode.NotFound, read.Status);
            Assert.EndsWith("product-not-found.md", read.ProblemType);
            Assert.Equal(sku, read.ProblemSku);
        }
    }

    [Theory]
    [InlineData("T SKU ", "with a space")]
    [InlineData("Т-КИР-", "in Cyrillic")]
    [InlineData("T+#&?-", "with URL characters")]
    [InlineData("T/SLASH-", "with a slash")]
    [InlineData("T%2F%41-", "that looks escaped")]
    public async Task ASkuWithCharactersSpecialInAddressesReadsCorrectly(string prefix, string because)
    {
        var sku = prefix + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        await Api.UpsertProductAsync(sku, new ProductSpec((await NewCategoryAsync()).Slug));

        var read = await Connector.GetProductAsync(sku);

        Assert.True(read.Status == HttpStatusCode.OK, $"a SKU {because}: {read.Body}");
        Assert.Equal(sku, read.Value!.Sku);
    }
}
