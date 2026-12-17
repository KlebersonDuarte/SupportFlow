using System.Text.Json.Nodes;
using Microsoft.OpenApi;
using SupportFlow.Api.Controllers;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace SupportFlow.Api;

internal sealed class RequestSchemaFilter : ISchemaFilter
{
    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (schema is not OpenApiSchema { Properties: { } properties } request) return;
        if (context.Type == typeof(EditUserRequest) || context.Type == typeof(EditCategoryRequest))
        {
            // PATCH allows omitted fields, but only a category description can be cleared.
            request.MinProperties = 1;
            foreach (var (name, field) in properties)
                if (name != "description" && field is OpenApiSchema text)
                    text.Type = JsonSchemaType.String;
        }

        if (!typeof(VersionRequest).IsAssignableFrom(context.Type) ||
            !properties.TryGetValue("rowVersion", out var fieldSchema) || fieldSchema is not OpenApiSchema version)
            return;

        // The validator counts decoded bytes. OpenAPI counts characters in the Base64 value.
        version.MinLength = version.MaxLength = 12;
        version.Examples = [JsonValue.Create("AAAAAAAAB9E=")!];
        version.Description = "Use a rowVersion da última consulta ou alteração do chamado (8 bytes em Base64).";
    }
}
