using System.Net;

namespace ShopConnector.UnitTests;

/// <summary>A product read the connector answers without the shop. SKUs the shop is asked for are integration tests.</summary>
public sealed class ProductReadTests : UnitTest
{
    [Theory]
    [InlineData(" ")]
    [InlineData("\t")]
    [InlineData("  ")]
    public async Task ABlankSkuIsNotFoundWithoutAskingTheShop(string sku)
    {
        var response = await Connector.GetAsync(ProductPath(sku), Key);

        Assert.Equal(HttpStatusCode.NotFound, response.Status);
        Assert.EndsWith("product-not-found.md", response.ProblemType);
    }
}
