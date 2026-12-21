using Microsoft.AspNetCore.OpenApi;
using System.Text.Json.Nodes;
using Microsoft.OpenApi;
using ShopConnector.Api.Contract;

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
                Description = "Shop-neutral, read-only access to the shop's catalog, and the inbound path for catalog change notifications, which are published to RabbitMQ (contracts/catalog-events.v1.asyncapi.yaml). Errors are RFC 9457 Problem Details whose type links to docs/connector/errors/.",
            };
            // The address depends on where the document is generated; consumers know where their connector runs.
            document.Servers = [];
            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes[SecuritySchemeName] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                Description = "One of the connector's API keys (CONNECTOR_KEYS__<n>__KEY). Each key holds scopes: catalog:read for the catalog reads, events:write for reporting changes; a key without the operation's scope gets 403 forbidden.",
            };
            return Task.CompletedTask;
        });

        // The request types are nullable only so the connector can name a missing field itself; the contract states the rules.
        options.AddSchemaTransformer((schema, context, _) =>
        {
            if (context.JsonTypeInfo.Type == typeof(ChangeNotification) && schema.Properties is { } fields)
            {
                fields["eventId"] = Text(100, "The sender's id of this notification, unique within the batch; an id already stored is a repeat.");
                fields["entityType"] = OneOf("What changed.", "product", "category");
                fields["entityId"] = Text(255, "The product's SKU or the category's slug.");
                fields["change"] = OneOf("changed (also for a new entity) or deleted.", "changed", "deleted");
                fields["occurredAt"] = new OpenApiSchema
                {
                    Type = JsonSchemaType.String,
                    Format = "date-time",
                    Description = "When the change happened, with Z or an offset (a time without a zone is refused).",
                };
            }
            else if (context.JsonTypeInfo.Type == typeof(ChangeBatch) && schema.Properties?["events"] is OpenApiSchema events)
            {
                events.Type = JsonSchemaType.Array;
                events.MinItems = 1;
                events.MaxItems = 100;
                events.Description = "1 to 100 notifications, validated together: any problem refuses the whole batch.";
            }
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

    private static OpenApiSchema Text(int maxLength, string description) =>
        new() { Type = JsonSchemaType.String, MinLength = 1, MaxLength = maxLength, Description = description };

    private static OpenApiSchema OneOf(string description, params string[] values) =>
        new() { Type = JsonSchemaType.String, Enum = [.. values.Select(value => (JsonNode)JsonValue.Create(value))], Description = description };
}
