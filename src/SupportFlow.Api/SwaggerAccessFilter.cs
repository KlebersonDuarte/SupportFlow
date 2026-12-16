using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;
using SupportFlow.Api.Controllers;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace SupportFlow.Api;

internal sealed class SwaggerAccessFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (context.ApiDescription.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
            operation.Security = [];

        // Both media types share one OpenAPI operation, even though MVC binds them separately.
        if (operation.RequestBody?.Content is not { } content) return;
        var requestType = context.MethodInfo.GetParameters().FirstOrDefault(p =>
            p.ParameterType == typeof(OpenTicketRequest) || p.ParameterType == typeof(CommentRequest))?.ParameterType;
        if (requestType is null) return;
        var schema = context.SchemaRepository.Schemas[requestType.Name];
        var fields = new Dictionary<string, IOpenApiSchema>(schema.Properties!)
        {
            ["files"] = new OpenApiSchema
            {
                Type = JsonSchemaType.Array, MinItems = 1, MaxItems = AttachmentInput.MaxCount,
                Description = "Até três arquivos PNG, JPEG ou PDF de até 5 MB cada.",
                Items = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" }
            }
        };
        content["multipart/form-data"] = new OpenApiMediaType
        {
            Schema = new OpenApiSchema { Type = JsonSchemaType.Object, Properties = fields, Required = fields.Keys.ToHashSet() }
        };
    }
}
