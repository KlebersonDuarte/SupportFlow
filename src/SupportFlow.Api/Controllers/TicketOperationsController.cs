using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupportFlow.Core;

namespace SupportFlow.Api.Controllers;

public class VersionRequest
{
    [Required, MinLength(8), MaxLength(8)]
    public required byte[] RowVersion { get; init; }
}

public sealed class ResolutionRequest : VersionRequest
{
    [Required(ErrorMessage = "O campo solução é obrigatório.")]
    [MaxLength(TicketSolution.MaxLength, ErrorMessage = "O campo solução aceita até 4000 caracteres.")]
    public required string Resolution { get; init; }
}

public sealed class AssignmentRequest : VersionRequest
{
    [Range(1L, long.MaxValue)] public required long AssigneeId { get; init; }
}

public class ReasonRequest : VersionRequest
{
    [Required, MaxLength(1000)] public required string Reason { get; init; }
}

public sealed class TransferRequest : ReasonRequest
{
    [Range(1L, long.MaxValue)] public required long AssigneeId { get; init; }
}

public sealed class PriorityRequest : ReasonRequest
{
    public required Priority Priority { get; init; }
}

public sealed class CategoryRequest : VersionRequest
{
    [Range(1, int.MaxValue)] public required int CategoryId { get; init; }
}

public sealed record TicketUpdate(string Protocol, TicketStatus Status, Priority Priority,
    CategoryInfo Category, Person? Assignee, DateTime UpdatedAt, byte[] RowVersion)
{
    public static TicketUpdate From(Ticket ticket) => new(TicketProtocol.Format(ticket.Protocol),
        ticket.Status, ticket.Priority, new(ticket.CategoryId, ticket.Category.Name),
        ticket.Assignee is null ? null : new(ticket.Assignee.Id, ticket.Assignee.FullName),
        DateTime.SpecifyKind(ticket.UpdatedAt, DateTimeKind.Utc), ticket.RowVersion);
}

[ApiController, Route("api/v1/tickets/{protocol}"), Authorize]
[Consumes("application/json")]
[ProducesResponseType<TicketUpdate>(200)]
[ProducesResponseType<ProblemDetails>(400), ProducesResponseType<ProblemDetails>(401)]
[ProducesResponseType<ProblemDetails>(403), ProducesResponseType<ProblemDetails>(404)]
[ProducesResponseType<ProblemDetails>(409)]
public sealed class TicketOperationsController(ITicketStore tickets, CurrentAccount account) : ControllerBase
{
    [HttpPost("claim")]
    public Task<IActionResult> Claim(string protocol, VersionRequest request, CancellationToken ct) =>
        Change(protocol, new(TicketAction.Claimed, request.RowVersion), ct);

    [HttpPost("assign"), ProducesResponseType<ProblemDetails>(422)]
    public Task<IActionResult> Assign(string protocol, AssignmentRequest request, CancellationToken ct) =>
        Change(protocol, new(TicketAction.Assigned, request.RowVersion, AssigneeId: request.AssigneeId), ct);

    [HttpPost("transfer"), ProducesResponseType<ProblemDetails>(422)]
    public Task<IActionResult> Transfer(string protocol, TransferRequest request, CancellationToken ct) =>
        Change(protocol, new(TicketAction.Transferred, request.RowVersion, request.Reason, request.AssigneeId), ct);

    [HttpPost("return-to-queue")]
    public Task<IActionResult> ReturnToQueue(string protocol, ReasonRequest request, CancellationToken ct) =>
        Change(protocol, new(TicketAction.ReturnedToQueue, request.RowVersion, request.Reason), ct);

    [HttpPatch("category"), ProducesResponseType<ProblemDetails>(422)]
    public Task<IActionResult> ChangeCategory(string protocol, CategoryRequest request, CancellationToken ct) =>
        Change(protocol, new(TicketAction.CategoryChanged, request.RowVersion, CategoryId: request.CategoryId), ct);

    [HttpPatch("priority")]
    public Task<IActionResult> ChangePriority(string protocol, PriorityRequest request, CancellationToken ct) =>
        Change(protocol, new(TicketAction.PriorityChanged, request.RowVersion, request.Reason, Priority: request.Priority), ct);

    [HttpPost("resolve")]
    public Task<IActionResult> Resolve(string protocol, ResolutionRequest request, CancellationToken ct) =>
        Change(protocol, new(TicketAction.Resolved, request.RowVersion, Resolution: request.Resolution), ct);

    [HttpPost("confirm")]
    public Task<IActionResult> Confirm(string protocol, VersionRequest request, CancellationToken ct) =>
        Change(protocol, new(TicketAction.Confirmed, request.RowVersion), ct);

    [HttpPost("reopen")]
    public Task<IActionResult> Reopen(string protocol, ReasonRequest request, CancellationToken ct) =>
        Change(protocol, new(TicketAction.Reopened, request.RowVersion, request.Reason), ct);

    [HttpPost("cancel")]
    public Task<IActionResult> Cancel(string protocol, ReasonRequest request, CancellationToken ct) =>
        Change(protocol, new(TicketAction.Cancelled, request.RowVersion, request.Reason), ct);

    [HttpPost("administrative-close")]
    public Task<IActionResult> AdministrativeClose(string protocol, ReasonRequest request, CancellationToken ct) =>
        Change(protocol, new(TicketAction.AdministrativelyClosed, request.RowVersion, request.Reason), ct);

    private async Task<IActionResult> Change(string protocol, TicketChange change, CancellationToken ct)
    {
        if (!TicketProtocol.TryParse(protocol, out var number)) return Missing();
        var result = await tickets.ChangeAsync(account.User, number, change, ct);
        return result.Error switch
        {
            null => Ok(TicketUpdate.From(result.Ticket!)),
            ChangeError.NotFound => Missing(),
            ChangeError.Forbidden => ApiErrors.Result(HttpContext, 403, "FORBIDDEN",
                "Você não tem permissão para esta ação."),
            ChangeError.StaleVersion => ApiErrors.Result(HttpContext, 409, "TICKET_VERSION_CONFLICT",
                "O chamado foi atualizado. Consulte a versão atual antes de tentar novamente."),
            ChangeError.InvalidState => ApiErrors.Result(HttpContext, 409, "INVALID_TICKET_STATE",
                "Esta ação não se aplica à situação atual do chamado."),
            ChangeError.InvalidAssignee => ApiErrors.Result(HttpContext, 422, "INVALID_ASSIGNEE",
                "Selecione um técnico ativo diferente do responsável atual."),
            ChangeError.InvalidCategory => ApiErrors.Result(HttpContext, 422, "INVALID_CATEGORY",
                "Selecione uma categoria ativa."),
            ChangeError.InvalidInput => ApiErrors.Result(HttpContext, 400, "VALIDATION_ERROR",
                "Verifique os dados fornecidos."),
            _ => throw new InvalidOperationException()
        };
    }

    private ObjectResult Missing() => ApiErrors.Result(HttpContext, 404, "RESOURCE_NOT_FOUND",
        "Chamado não encontrado.");
}
