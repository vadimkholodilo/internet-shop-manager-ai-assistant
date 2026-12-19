using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace ShopConnector.UnitTests;

/// <summary>What the connector answered: status, headers and the parsed JSON body (null when empty or not JSON).</summary>
public sealed record ConnectorResponse(HttpStatusCode Status, JsonNode? Body, HttpResponseHeaders Headers, string? ContentType, string Text);

/// <summary>
/// The connector started in memory with the given settings. This is the only place, with <see cref="UnitTest"/>, that
/// knows the connector's paths and setting names, so a contract change touches the helpers, not the tests.
/// </summary>
internal sealed class ConnectorApp(IReadOnlyDictionary<string, string?> settings, Action<IServiceCollection>? services = null)
    : WebApplicationFactory<ConnectorOptions>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        foreach (var (name, value) in settings)
        {
            builder.UseSetting(name, value);
        }
        if (services is not null)
        {
            builder.ConfigureTestServices(services);
        }
    }

    /// <param name="key">Sent as the bearer token; null sends no Authorization header.</param>
    public async Task<ConnectorResponse> GetAsync(string pathAndQuery, string? key, string scheme = "Bearer")
    {
        using var client = CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, pathAndQuery);
        if (key is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue(scheme, key);
        }

        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        JsonNode? body = null;
        try
        {
            body = text.Length > 0 ? JsonNode.Parse(text) : null;
        }
        catch (System.Text.Json.JsonException)
        {
            // Not JSON; the text is kept for messages.
        }
        return new ConnectorResponse(response.StatusCode, body, response.Headers, response.Content.Headers.ContentType?.MediaType, text);
    }
}
