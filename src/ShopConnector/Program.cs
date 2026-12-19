using Microsoft.AspNetCore.Authorization;
using ShopClient;
using ShopConnector;
using ShopConnector.Authentication;
using ShopConnector.Contract;
using ShopConnector.Endpoints;

// The container health check runs the binary itself: the runtime image has no curl (research R9).
if (args is ["healthcheck"])
{
    return await HealthCheckCommand.RunAsync();
}

var builder = WebApplication.CreateSlimBuilder(args);

// JSON lines with scopes, so every line of a request carries its TraceId, the one in its problem documents (research R12).
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, ConnectorJsonContext.Default);
    // Numbers are numbers: the web default also accepts them as strings, which would make the contract say "integer or string".
    options.SerializerOptions.NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict;
});

builder.Services.AddSingleton(services => ConnectorOptions.From(services.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton(services =>
{
    var options = services.GetRequiredService<ConnectorOptions>();
    // Short timeout and one retry, so a hanging shop becomes shop-unavailable well within 15 seconds (research R8).
    return ShopClientFactory.CreateCatalogReadingClient(options.ShopType,
        new ShopConnection(options.ShopUrl, options.ShopReadApiKey) { RequestTimeout = TimeSpan.FromSeconds(5), MaxRetries = 1 });
});

builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = Problems.Customize);
builder.Services.AddExceptionHandler<ExceptionHandler>();

builder.Services.AddAuthentication(ApiKeyAuthenticationHandler.SchemeName)
    .AddScheme<ApiKeyAuthenticationOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationHandler.SchemeName, configureOptions: null);
builder.Services.AddOptions<ApiKeyAuthenticationOptions>(ApiKeyAuthenticationHandler.SchemeName)
    .Configure<ConnectorOptions>((authentication, connector) => authentication.ApiKey = connector.ConnectorApiKey);
// Secure by default: every endpoint needs the key unless it opts out with AllowAnonymous.
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder(ApiKeyAuthenticationHandler.SchemeName).RequireAuthenticatedUser().Build());

builder.Services.AddOpenApi(ConnectorOpenApi.Configure);

var app = builder.Build();

// Bad configuration stops start-up here, with a message naming the variable, instead of failing every request later.
_ = app.Services.GetRequiredService<ConnectorOptions>();
_ = app.Services.GetRequiredService<ICatalogReadingClient>();

app.UseExceptionHandler();
app.UseAuthentication();
app.UseAuthorization();

app.MapOpenApi().AllowAnonymous();
var v1 = app.MapGroup("/v1");
HealthEndpoints.Map(v1);
CatalogEndpoints.Map(v1);

await app.RunAsync();
return 0;
