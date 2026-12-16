using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupportFlow.Core;

namespace SupportFlow.Api.Controllers;

public sealed record OpenTicketRequest(
    [Required(ErrorMessage = "O campo título é obrigatório.")]
    [MaxLength(Ticket.MaxTitleLength, ErrorMessage = "O campo título aceita até 150 caracteres.")] string Title,
    [Required(ErrorMessage = "O campo descrição é obrigatório.")]
    [MaxLength(Ticket.MaxDescriptionLength, ErrorMessage = "O campo descrição aceita até 4000 caracteres.")] string Description,
    [Range(1, int.MaxValue, ErrorMessage = "O campo categoria deve ser um identificador positivo.")] int CategoryId);

public sealed record Person(long Id, string FullName);

public sealed record TicketDetails(string Protocol, string Title, string Description, TicketStatus Status,
    Priority Priority, CategoryInfo Category, Person Requester, Person? Assignee, DateTime CreatedAt,
    DateTime UpdatedAt, DateTime? ClosedAt, byte[] RowVersion)
{
    public static TicketDetails From(Ticket ticket) => new(
        TicketProtocol.Format(ticket.Protocol), ticket.Title, ticket.Description, ticket.Status, ticket.Priority,
        new(ticket.CategoryId, ticket.Category.Name), new(ticket.RequesterId, ticket.Requester.FullName),
        ticket.Assignee is null ? null : new(ticket.Assignee.Id, ticket.Assignee.FullName),
        DateTime.SpecifyKind(ticket.CreatedAt, DateTimeKind.Utc),
        DateTime.SpecifyKind(ticket.UpdatedAt, DateTimeKind.Utc),
        ticket.ClosedAt is DateTime closed ? DateTime.SpecifyKind(closed, DateTimeKind.Utc) : null,
        ticket.RowVersion);
}

[ApiController, Route("api/v1/tickets"), Authorize]
[ProducesResponseType<ProblemDetails>(401)]
public sealed class TicketsController(ITicketStore tickets, CurrentAccount account) : ControllerBase
{
    [HttpPost, Authorize(Roles = nameof(Role.Requester))]
    [Consumes("application/json")]
    [ProducesResponseType<TicketDetails>(201)]
    [ProducesResponseType<ProblemDetails>(400), ProducesResponseType<ProblemDetails>(403)]
    [ProducesResponseType<ProblemDetails>(422)]
    public async Task<ActionResult<TicketDetails>> Open(OpenTicketRequest request, CancellationToken ct)
    {
        var ticket = await tickets.OpenAsync(account.User, request.CategoryId, request.Title, request.Description, ct);
        if (ticket is null)
            return ApiErrors.Result(HttpContext, 422, "INVALID_CATEGORY", "Selecione uma categoria ativa.");

        var detail = TicketDetails.From(ticket);
        return Created($"/api/v1/tickets/{detail.Protocol}", detail);
    }
}
