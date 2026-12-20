namespace ShopConnector.Hosting;

/// <summary><c>shop-connector healthcheck</c>: exit 0 when the running connector answers its health endpoint with 200.</summary>
internal static class HealthCheckCommand
{
    public static async Task<int> RunAsync()
    {
        var port = Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")?.Split(';', ',')[0] ?? "8080";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            using var response = await http.GetAsync($"http://localhost:{port}{Api.HealthEndpoints.Path}");
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return 1;
        }
    }
}
