using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace ShopConnector.Api;

/// <summary>What the generated OpenAPI document says beyond the endpoints themselves: title, the bearer key, parameter types.</summary>
internal static class ConnectorOpenApi
{
    private const string SecuritySchemeName = "Bearer";

    public static void Configure(OpenApiOptions options)
    {
        options.AddDocumentTransformer((document, _, _) =>
        {
            document.Info = new OpenApiInfo
            {
                Title = "Shop Connector",
                Version = "v1",
                Description = "Shop-neutral, read-only access to the shop's catalog. Errors are RFC 9457 Problem Details whose type links to docs/connector/errors/.",
            };
            // The address depends on where the document is generated; consumers know where their connector runs.
            document.Servers = [];
            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes[SecuritySchemeName] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                Description = "The connector's API key (CONNECTOR_API_KEY).",
            };
            return Task.CompletedTask;
        });

        options.AddOperationTransformer((operation, context, _) =>
        {
            var anonymous = context.Description.ActionDescriptor.EndpointMetadata
                .OfType<Microsoft.AspNetCore.Authorization.IAllowAnonymous>().Any();
            if (!anonymous)
            {
                operation.Security ??= [];
                operation.Security.Add(new OpenApiSecurityRequirement
                {
                    [new OpenApiSecuritySchemeReference(SecuritySchemeName, context.Document)] = [],
                });
            }

            // The paging parameters are read as text so that a bad value becomes the invalid-request problem, but they are integers.
            foreach (var parameter in operation.Parameters ?? [])
            {
                if (parameter is OpenApiParameter concrete && parameter.Name is Paging.PageParameter or Paging.PageSizeParameter)
                {
                    var isPage = parameter.Name == Paging.PageParameter;
                    concrete.Schema = new OpenApiSchema
                    {
                        Type = JsonSchemaType.Integer,
                        Format = "int32",
                        Minimum = "1",
                        Maximum = isPage ? null : Paging.MaxPageSize.ToString(),
                        Default = isPage ? Paging.DefaultPage : Paging.DefaultPageSize,
                    };
                }
            }
            return Task.CompletedTask;
        });
    }
}
