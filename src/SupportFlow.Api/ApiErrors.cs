using Microsoft.AspNetCore.Mvc;
using SupportFlow.Api.Controllers;
using SupportFlow.Core;

namespace SupportFlow.Api;

internal static class ApiErrors
{
    public static ObjectResult Administration(HttpContext context, AdminError error) => error switch
    {
        AdminError.NotFound => Result(context, 404, "RESOURCE_NOT_FOUND", "Registro não encontrado."),
        AdminError.InvalidSession => Result(context, 401, "INVALID_TOKEN", "Autenticação inválida ou expirada."),
        AdminError.DuplicateEmail => Result(context, 409, "DUPLICATE_EMAIL", "E-mail já cadastrado."),
        AdminError.DuplicateCategory => Result(context, 409, "DUPLICATE_CATEGORY", "Categoria já cadastrada."),
        AdminError.LastActiveAdmin => Result(context, 409, "LAST_ACTIVE_ADMIN",
            "É preciso manter pelo menos um administrador ativo."),
        AdminError.TechnicianBusy => Result(context, 409, "TECHNICIAN_BUSY",
            "Transfira ou devolva os chamados em atendimento antes de desativar o técnico."),
        _ => Result(context, 409, "CONCURRENT_UPDATE", "O registro foi alterado. Consulte os dados atuais.")
    };

    // The key belongs to this requester, who can learn here what an earlier attempt opened.
    public static ObjectResult KeyReused(HttpContext context, Ticket original)
    {
        var result = Result(context, 409, "IDEMPOTENCY_KEY_REUSED",
            "Esta chave já foi usada para abrir outro chamado.");
        ((ProblemDetails)result.Value!).Extensions["protocol"] = TicketDetails.From(original).Protocol;
        return result;
    }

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
