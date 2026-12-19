using ShopClient;
using ShopConnector.Contract;

namespace ShopConnector.UnitTests;

/// <summary>How library values look in the contract: exact money, empty values never null, the shop's order kept.</summary>
public sealed class ContractMappingTests : UnitTest
{
    private static readonly ProductView Full = new(
        "WB-1", "Наушники", "Xiaomi", ["naushniki", "audio"], "Беспроводные",
        [new ShopClient.ProductAttribute("Тип подключения", "Bluetooth 5.3"), new ShopClient.ProductAttribute("Время работы", "42 ч")],
        4990m, 12, new Uri("http://shop.example/index.php?route=product/product&product_id=42"),
        [new Uri("http://shop.example/image/main.jpg"), new Uri("http://shop.example/image/second.jpg")]);

    [Theory]
    [InlineData("4990", "4990.00")]
    [InlineData("0.5", "0.50")]
    [InlineData("1234567.891", "1234567.89")]
    [InlineData("0.005", "0.01")]
    public void PricesHaveExactlyTwoFractionDigitsAndNoGrouping(string price, string amount) =>
        Assert.Equal(new Money(amount, "RUB"), ContractMapping.ToMoney(decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void EveryFieldIsCarriedOverInTheShopsOrder()
    {
        var product = Full.ToContract();

        Assert.Equal(("WB-1", "Наушники", "Xiaomi", "Беспроводные", 12), (product.Sku, product.Name, product.Brand, product.Description, product.Quantity));
        Assert.Equal(["naushniki", "audio"], product.Categories);
        Assert.Equal(["Тип подключения", "Время работы"], product.Attributes.Select(a => a.Name));
        Assert.Equal("http://shop.example/index.php?route=product/product&product_id=42", product.Url);
        Assert.Equal(["http://shop.example/image/main.jpg", "http://shop.example/image/second.jpg"], product.Images);
    }

    [Fact]
    public void MissingDataIsEmptyNeverNull()
    {
        var product = (Full with { Brand = null!, Description = null!, Categories = null!, Attributes = null!, Images = null! }).ToContract();

        Assert.Equal("", product.Brand);
        Assert.Equal("", product.Description);
        Assert.Empty(product.Categories);
        Assert.Empty(product.Attributes);
        Assert.Empty(product.Images);
    }

    [Fact]
    public void ACategoryKeepsItsParent()
    {
        Assert.Equal(new Category("naushniki", "Наушники", "audio"), new CategoryView("naushniki", "Наушники", "audio").ToContract());
        Assert.Null(new CategoryView("audio", "Аудио", null).ToContract().Parent);
    }
}
