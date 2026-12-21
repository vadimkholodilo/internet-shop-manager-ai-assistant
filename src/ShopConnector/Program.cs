using ShopClient;
using ShopConnector.Api;
using ShopConnector.Application;
using ShopConnector.Hosting;
using ShopConnector.Messaging;
using ShopConnector.Persistence;
using ShopConnector.Worker;

// The composition root: settings, the shop (from the shared library), the use cases, the database and the broker, the
// HTTP adapter and the background workers.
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

// Received, published and clean-up times; the clean-up test replaces it with a fake clock (research R11).
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddConnectorApplication();
builder.Services.AddConnectorPersistence(services => services.GetRequiredService<ConnectorOptions>().EventStoreConnectionString);
builder.Services.AddConnectorMessaging(services => services.GetRequiredService<ConnectorOptions>().BrokerUrl);
builder.Services.AddConnectorWorker();
builder.Services.AddConnectorApi(services => services.GetRequiredService<ConnectorOptions>().Keys);

var app = builder.Build();

// Bad configuration stops start-up here, with a message naming the variable, instead of failing every request later.
_ = app.Services.GetRequiredService<ConnectorOptions>();
_ = app.Services.GetRequiredService<ICatalogReadingClient>();

app.MapConnectorApi();

await app.RunAsync();
return 0;
