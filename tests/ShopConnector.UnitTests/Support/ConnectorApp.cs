using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

using ShopConnector.Hosting;

namespace ShopConnector.UnitTests;

/// <summary>What the connector answered: status, headers and the parsed JSON body (null when empty or not JSON).</summary>
public sealed record ConnectorResponse(HttpStatusCode Status, JsonNode? Body, HttpResponseHeaders Headers, string? ContentType, string Text)
{
    // The contract's JSON names, for the tests to read through.

    /// <summary>The problem document's type, or null.</summary>
    public string? ProblemType => Field("type");

    public int? ProblemStatus => Object?["status"]?.GetValue<int>();

    public string? ProblemTitle => Field("title");

    public string? ProblemInstance => Field("instance");

    /// <summary>The id that is also on the request's log lines.</summary>
    public string? TraceId => Field("traceId");

    /// <summary>The parameters a validation problem names, in order.</summary>
    public IReadOnlyList<string> InvalidParameters => [.. (Object?["errors"]?.AsObject() ?? []).Select(e => e.Key).Order()];

    /// <summary>Whether the body carries catalog data (a product list or a product), as opposed to only a problem.</summary>
    public bool HasCatalogData => Object?["items"] is not null || Object?["sku"] is not null;

    /// <summary>The scope a forbidden problem names, or null.</summary>
    public string? ProblemScope => Field("scope");

    /// <summary>The health document's connector status and shop status.</summary>
    public (string? Status, string? Shop) Health => (Field("status"), Field("shop"));

    private JsonObject? Object => Body as JsonObject;

    private string? Field(string name) => Object?[name]?.GetValue<string>();
}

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
    public Task<ConnectorResponse> GetAsync(string pathAndQuery, string? key, string scheme = "Bearer") =>
        SendAsync(HttpMethod.Get, pathAndQuery, key, json: null, scheme);

    /// <summary>Posts the text as a JSON body.</summary>
    public Task<ConnectorResponse> PostAsync(string path, string? key, string body) =>
        SendAsync(HttpMethod.Post, path, key, body);

    public async Task<ConnectorResponse> SendAsync(HttpMethod method, string pathAndQuery, string? key, string? json, string scheme = "Bearer")
    {
        using var client = CreateClient();
        using var request = new HttpRequestMessage(method, pathAndQuery);
        if (json is not null)
        {
            request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        }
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
