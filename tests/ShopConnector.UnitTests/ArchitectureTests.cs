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
/// use cases, use cases know neither HTTP nor a particular shop, and nothing takes the client that writes.
/// </summary>
public sealed class ArchitectureTests : UnitTest
{
    // Types are seen only in loaded assemblies; whatever the connector could use from ASP.NET Core is in one it references.
    private static readonly Architecture Layers = new ArchLoader()
        .LoadAssemblies([
            typeof(ConnectorOptions).Assembly,
            typeof(ICatalogReadingClient).Assembly,
            .. typeof(ConnectorOptions).Assembly.GetReferencedAssemblies()
                .Where(name => name.Name is { } assembly && (assembly.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
                    || assembly.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
                    || assembly.StartsWith("Npgsql", StringComparison.Ordinal)
                    || assembly.StartsWith("RabbitMQ.Client", StringComparison.Ordinal)))
                .Select(System.Reflection.Assembly.Load),
        ])
        .Build();

    private static GivenTypesConjunction Layer(string name) =>
        Types().That().ResideInNamespaceMatching($@"^ShopConnector\.{name}(\..+)?$");

    private static GivenTypesConjunction Namespace(string pattern) =>
        Types().That().ResideInNamespaceMatching($@"^{pattern}(\..+)?$");

    // The library keeps its shop-neutral types in ShopClient and each shop's code in a namespace below it.
    private static IObjectProvider<IType> ShopSpecific =>
        Types().That().ResideInNamespaceMatching(@"^ShopClient\..+$")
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
            .NotDependOnAny(Types().That().AreAssignableTo(typeof(IShopClient)).As("the shop clients"))
            .AndShould().NotDependOnAny(Layer("Hosting"))
            .Check(Layers);

    [Fact]
    public void TheConnectorNeverTakesTheClientThatWrites() =>
        Types().That().ResideInNamespaceMatching(@"^ShopConnector(\..+)?$").Should()
            .NotDependOnAny(Types().That().Are(typeof(ICatalogLoadingClient)))
            .Check(Layers);

    [Fact]
    public void UseCasesKnowNeitherTheDatabaseNorTheBroker() =>
        Layer("Application").Should()
            .NotDependOnAny(Namespace(@"Microsoft\.EntityFrameworkCore"))
            .AndShould().NotDependOnAny(Namespace("Npgsql"))
            .AndShould().NotDependOnAny(Namespace(@"RabbitMQ\.Client"))
            .AndShould().NotDependOnAny(Layer("Persistence")).AndShould().NotDependOnAny(Layer("Messaging"))
            .AndShould().NotDependOnAny(Layer("Worker"))
            .Check(Layers);

    [Fact]
    public void InboundAdaptersReachStorageAndTheBrokerOnlyThroughUseCases() =>
        Types().That().ResideInNamespaceMatching(@"^ShopConnector\.(Api|Worker)(\..+)?$").Should()
            .NotDependOnAny(Layer("Persistence")).AndShould().NotDependOnAny(Layer("Messaging"))
            .Check(Layers);

    [Fact]
    public void OutboundAdaptersKnowNoInboundAdapter() =>
        Types().That().ResideInNamespaceMatching(@"^ShopConnector\.(Persistence|Messaging)(\..+)?$").Should()
            .NotDependOnAny(Layer("Api")).AndShould().NotDependOnAny(Layer("Worker"))
            .Check(Layers);

    [Fact]
    public void TheWorkerKnowsNoHttp() =>
        Layer("Worker").Should()
            .NotDependOnAny(Namespace(@"Microsoft\.AspNetCore"))
            .Check(Layers);
}
