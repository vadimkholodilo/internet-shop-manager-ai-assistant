using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using ShopConnector.Api.Authentication;
using ShopConnector.Api.Contract;

namespace ShopConnector.Api;

/// <summary>The HTTP adapter: JSON, problem documents, the API key, OpenAPI, and the /v1 endpoints.</summary>
internal static class ApiServices
{
    /// <param name="connectorApiKey">The key consumers send as a bearer token, resolved when the scheme is first used.</param>
    public static IServiceCollection AddConnectorApi(this IServiceCollection services, Func<IServiceProvider, string> connectorApiKey)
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
            .Configure<IServiceProvider>((authentication, provider) => authentication.ApiKey = connectorApiKey(provider));
        // Secure by default: every endpoint needs the key unless it opts out with AllowAnonymous.
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder(ApiKeyAuthenticationHandler.SchemeName).RequireAuthenticatedUser().Build());

        services.AddOpenApi(ConnectorOpenApi.Configure);
        return services;
    }

    public static WebApplication MapConnectorApi(this WebApplication app)
    {
        app.UseExceptionHandler();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapOpenApi().AllowAnonymous();
        var v1 = app.MapGroup(ApiVersion.V1);
        HealthEndpoints.Map(v1);
        CatalogEndpoints.Map(v1);
        return app;
    }
}
