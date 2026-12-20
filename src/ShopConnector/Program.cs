using ShopClient;
using ShopConnector.Api;
using ShopConnector.Application;
using ShopConnector.Hosting;

// The composition root: settings, the shop (from the shared library), the use cases and the HTTP adapter.
// See docs/architecture.md for the layers and the rules between them.

// The container health check runs the binary itself: the runtime image has no curl (research R9).
if (args is ["healthcheck"])
{
    return await HealthCheckCommand.RunAsync();
}

var builder = WebApplication.CreateSlimBuilder(args);

// JSON lines with scopes, so every line of a request carries its TraceId, the one in its problem documents (research R12).
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);

builder.Services.AddSingleton(services => ConnectorOptions.From(services.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton(services =>
{
    var options = services.GetRequiredService<ConnectorOptions>();
    return ShopClientFactory.CreateCatalogReadingClient(options.ShopType, options.Shop, services.GetRequiredService<ILoggerFactory>().CreateLogger("ShopClient"));
});

builder.Services.AddConnectorApplication();
builder.Services.AddConnectorApi(services => services.GetRequiredService<ConnectorOptions>().ConnectorApiKey);

var app = builder.Build();

// Bad configuration stops start-up here, with a message naming the variable, instead of failing every request later.
_ = app.Services.GetRequiredService<ICatalogReadingClient>();

app.MapConnectorApi();

await app.RunAsync();
return 0;
