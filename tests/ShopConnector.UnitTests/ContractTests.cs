using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShopConnector.UnitTests;

/// <summary>
/// SC-006: the committed contract (contracts/shop-connector.v1.json) and the running service never disagree. After a
/// deliberate change to an endpoint, regenerate it: <c>UPDATE_CONTRACT=1 dotnet test tests/ShopConnector.UnitTests --filter Contract</c>.
/// </summary>
public sealed class ContractTests : UnitTest
{
    private static readonly string CommittedPath = Path.Combine(Repository.Root, "contracts", "shop-connector.v1.json");

    [Fact]
    public async Task TheCommittedContractIsWhatTheServiceServes()
    {
        var response = await Connector.GetAsync(OpenApiPath, key: null);
        Assert.Equal(HttpStatusCode.OK, response.Status);
        var served = JsonNode.Parse(response.Text)!;

        if (Environment.GetEnvironmentVariable("UPDATE_CONTRACT") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CommittedPath)!);
            await File.WriteAllTextAsync(CommittedPath, served.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            return;
        }

        Assert.True(File.Exists(CommittedPath), $"{CommittedPath} is missing; generate it with UPDATE_CONTRACT=1.");
        var committed = JsonNode.Parse(await File.ReadAllTextAsync(CommittedPath))!;
        Assert.True(JsonNode.DeepEquals(committed, served),
            "The service's OpenAPI document differs from contracts/shop-connector.v1.json. If the change is intended, "
            + "regenerate the file with UPDATE_CONTRACT=1 and review the diff; otherwise fix the endpoint.");
    }
}
