using Microsoft.AspNetCore.Mvc;

namespace SupportFlow.Api;

internal static class ApiErrors
{
    public static IActionResult Validation(ActionContext context)
    {
        var errors = context.ModelState.Where(p => p.Value?.Errors.Count > 0)
            .ToDictionary(p => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(p.Key),
                p => p.Value!.Errors.Select(e => e.ErrorMessage.StartsWith("O campo ", StringComparison.Ordinal)
                    ? e.ErrorMessage : "Valor inválido.").ToArray());

        return Result(context.HttpContext, 400, "VALIDATION_ERROR", "Dados inválidos.", errors);
    }

    public static ObjectResult Result(HttpContext context, int status, string code, string message,
        Dictionary<string, string[]>? errors = null)
    {
        var details = Create(context, status, code, message);
        if (errors != null) details.Extensions["errors"] = errors;
        return new ObjectResult(details) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }

    public static Task WriteAsync(HttpContext context, int status, string code, string message)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(Create(context, status, code, message),
            options: null, contentType: "application/problem+json");
    }

    private static ProblemDetails Create(HttpContext context, int status, string code, string title) =>
        new()
        {
            Status = status, Title = title,
            Type = "urn:supportflow:" + code.ToLowerInvariant().Replace('_', '-'),
            Extensions = { ["code"] = code, ["traceId"] = context.TraceIdentifier }
        };
}
