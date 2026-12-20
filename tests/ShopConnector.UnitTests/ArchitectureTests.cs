using ArchUnitNET.Domain;
using ArchUnitNET.Fluent;
using ArchUnitNET.Fluent.Syntax.Elements.Types;
using ArchUnitNET.Loader;
using ArchUnitNET.xUnit;
using ShopClient;
using ShopConnector.Hosting;
using static ArchUnitNET.Fluent.ArchRuleDefinition;

namespace ShopConnector.UnitTests;

/// <summary>
/// The layer rules in docs/architecture.md, so they hold as the connector grows: adapters reach the shop only through
/// use cases, and use cases know neither HTTP nor a particular shop.
/// </summary>
public sealed class ArchitectureTests : UnitTest
{
    // Types are seen only in loaded assemblies; whatever the connector could use from ASP.NET Core is in one it references.
    private static readonly Architecture Layers = new ArchLoader()
        .LoadAssemblies([
            typeof(ConnectorOptions).Assembly,
            typeof(ICatalogReadingClient).Assembly,
            .. typeof(ConnectorOptions).Assembly.GetReferencedAssemblies()
                .Where(name => name.Name?.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) == true)
                .Select(System.Reflection.Assembly.Load),
        ])
        .Build();

    private static GivenTypesConjunction Layer(string name) =>
        Types().That().ResideInNamespaceMatching($@"^ShopConnector\.{name}(\..+)?$");

    private static IObjectProvider<IType> ShopSpecific =>
        Types().That().ResideInNamespaceMatching(@"^ShopClient\.OpenCart(\..+)?$")
            .Or().Are(typeof(ShopClientFactory)).As("shop-specific code and the client factory");

    [Fact]
    public void UseCasesKnowNeitherTheAdaptersNorHttp() =>
        Layer("Application").Should()
            .NotDependOnAny(Layer("Api")).AndShould().NotDependOnAny(Layer("Hosting"))
            .AndShould().NotDependOnAny(Types().That().ResideInNamespaceMatching(@"^Microsoft\.AspNetCore(\..+)?$"))
            .Check(Layers);

    [Fact]
    public void NeitherLayerDependsOnAParticularShop() =>
        Types().That().ResideInNamespaceMatching(@"^ShopConnector\.(Application|Api)(\..+)?$").Should()
            .NotDependOnAny(ShopSpecific)
            .Check(Layers);

    [Fact]
    public void TheHttpAdapterReachesTheShopOnlyThroughUseCases() =>
        Layer("Api").Should()
            .NotDependOnAny(Types().That().Are(typeof(IShopClient), typeof(ICatalogReadingClient)))
            .AndShould().NotDependOnAny(Layer("Hosting"))
            .Check(Layers);
}
