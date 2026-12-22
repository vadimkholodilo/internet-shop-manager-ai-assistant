using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using ShopConnector.Api.Authentication;
using ShopConnector.Api.Contract;

namespace ShopConnector.Api;

/// <summary>The HTTP adapter: JSON, problem documents, the API key, OpenAPI, and the /v1 endpoints.</summary>
internal static class ApiServices
{
    /// <param name="keys">The keys clients send as bearer tokens, resolved when the scheme is first used.</param>
    public static IServiceCollection AddConnectorApi(this IServiceCollection services, Func<IServiceProvider, IReadOnlyList<ConnectorKey>> keys)
    {
        services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.TypeInfoResolverChain.Insert(0, ConnectorJsonContext.Default);
            // Numbers are numbers: the web default also accepts them as strings, which would make the contract say "integer or string".
            options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
        });

        services.AddProblemDetails(options => options.CustomizeProblemDetails = Problems.Customize);
        services.AddExceptionHandler<ExceptionHandler>();

        services.AddAuthentication(ApiKeyAuthenticationHandler.SchemeName)
            .AddScheme<ApiKeyAuthenticationOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationHandler.SchemeName, configureOptions: null);
        services.AddOptions<ApiKeyAuthenticationOptions>(ApiKeyAuthenticationHandler.SchemeName)
            .Configure<IServiceProvider>((authentication, provider) => authentication.SetKeys(keys(provider)));
        // One policy per scope, named after it; secure by default: every endpoint needs a key unless it opts out with AllowAnonymous.
        var authorization = services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder(ApiKeyAuthenticationHandler.SchemeName).RequireAuthenticatedUser().Build());
        foreach (var scope in Scopes.All)
        {
            authorization.AddPolicy(scope, policy => policy
                .AddAuthenticationSchemes(ApiKeyAuthenticationHandler.SchemeName)
                .RequireAuthenticatedUser()
                .RequireClaim(ApiKeyAuthenticationHandler.ScopeClaim, scope));
        }

        services.AddOpenApi(ConnectorOpenApi.Configure);
        return services;
    }

    public static WebApplication MapConnectorApi(this WebApplication app)
    {
        // Authentication first, then the key's name as a log scope, then the exception handler: the handler's log lines
        // and the problem's log entry are written inside the scope, so failed requests name their client too.
        app.UseAuthentication();
        // The key's name on every later log line of the request (the key itself is never logged).
        app.Use(async (context, next) =>
        {
            var client = context.User.Identity?.IsAuthenticated == true ? context.User.Identity.Name : null;
            if (client is null)
            {
                await next(context);
                return;
            }
            var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ShopConnector.Api");
            using (logger.BeginScope(new Dictionary<string, object> { ["Client"] = client }))
            {
                await next(context);
            }
        });
        app.UseExceptionHandler();
        app.UseAuthorization();

        app.MapOpenApi().AllowAnonymous();
        var v1 = app.MapGroup(ApiVersion.V1);
        HealthEndpoints.Map(v1);
        CatalogEndpoints.Map(v1);
        EventEndpoints.Map(v1);
        return app;
    }
}
