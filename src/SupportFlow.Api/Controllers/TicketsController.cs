using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupportFlow.Core;

namespace SupportFlow.Api.Controllers;

public sealed class OpenTicketRequest
{
    [Required(ErrorMessage = "O campo título é obrigatório.")]
    [MaxLength(Ticket.MaxTitleLength, ErrorMessage = "O campo título aceita até 150 caracteres.")]
    public required string Title { get; init; }

    [Required(ErrorMessage = "O campo descrição é obrigatório.")]
    [MaxLength(Ticket.MaxDescriptionLength, ErrorMessage = "O campo descrição aceita até 4000 caracteres.")]
    public required string Description { get; init; }

    [Range(1, int.MaxValue, ErrorMessage = "O campo categoria deve ser um identificador positivo.")]
    public required int CategoryId { get; init; }
}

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
    private const string KeyHeader = "Idempotency-Key";

    [HttpGet]
    [ProducesResponseType<TicketPage>(200), ProducesResponseType<ProblemDetails>(400)]
    public async Task<TicketPage> List([FromQuery] QueueRequest request, CancellationToken ct)
    {
        var result = await tickets.ListAsync(account.User, request.ToFilter(), ct);
        return new TicketPage(result.Items.Select(TicketSummary.From).ToArray(), request.Page, request.PageSize,
            result.Total, (int)Math.Ceiling((double)result.Total / request.PageSize));
    }

    [HttpPost, Authorize(Roles = nameof(Role.Requester)), ApiExplorerSettings(IgnoreApi = true)]
    [Consumes("multipart/form-data")]
    public async Task<ActionResult<TicketDetails>> OpenWithFiles([FromForm] OpenTicketRequest request,
        [FromHeader(Name = KeyHeader)] Guid? key, CancellationToken ct)
    {
        var (files, error) = await AttachmentInput.ReadAsync(HttpContext, ct);
        if (error is not null) return error;
        return await CreateTicket(request, files, key, ct);
    }

    [HttpPost, Authorize(Roles = nameof(Role.Requester))]
    [Consumes("application/json")]
    [ProducesResponseType<TicketDetails>(201), ProducesResponseType<TicketDetails>(200)]
    [ProducesResponseType<ProblemDetails>(400), ProducesResponseType<ProblemDetails>(403)]
    [ProducesResponseType<ProblemDetails>(413), ProducesResponseType<ProblemDetails>(415)]
    [ProducesResponseType<ProblemDetails>(409), ProducesResponseType<ProblemDetails>(422)]
    public Task<ActionResult<TicketDetails>> Open(OpenTicketRequest request,
        [FromHeader(Name = KeyHeader)] Guid? key, CancellationToken ct) =>
        CreateTicket(request, [], key, ct);

    private async Task<ActionResult<TicketDetails>> CreateTicket(OpenTicketRequest request,
        IReadOnlyList<Upload> files, Guid? key, CancellationToken ct)
    {
        var result = await tickets.OpenAsync(account.User, request.CategoryId, request.Title, request.Description,
            files, key, ct);
        if (result.Error == ChangeError.Forbidden)
            return ApiErrors.Result(HttpContext, 403, "FORBIDDEN", "Você não tem permissão para esta ação.");
        if (result.Error == ChangeError.InvalidCategory)
            return ApiErrors.Result(HttpContext, 422, "INVALID_CATEGORY", "Selecione uma categoria ativa.");
        if (result.Error == ChangeError.KeyReused)
            return ApiErrors.Result(HttpContext, 409, "IDEMPOTENCY_KEY_REUSED",
                "Esta chave já foi usada para abrir outro chamado.");

        var detail = TicketDetails.From(result.Ticket!);
        if (result.Repeated) return detail;
        var path = Url.Action(nameof(Get), new { protocol = detail.Protocol })
            ?? throw new InvalidOperationException("Ticket route not found.");
        return Created(path, detail);
    }

    [HttpGet("{protocol}")]
    [ProducesResponseType<TicketDetails>(200), ProducesResponseType<ProblemDetails>(404)]
    public async Task<ActionResult<TicketDetails>> Get(string protocol, CancellationToken ct)
    {
        if (!TicketProtocol.TryParse(protocol, out var number)) return Missing();
        var ticket = await tickets.FindAsync(account.User, number, ct);
        if (ticket is null) return Missing();
        return TicketDetails.From(ticket);
    }

    [HttpGet("{protocol}/history")]
    [ProducesResponseType<HistoryPage>(200), ProducesResponseType<ProblemDetails>(400)]
    [ProducesResponseType<ProblemDetails>(404)]
    public async Task<ActionResult<HistoryPage>> History(string protocol, CancellationToken ct,
        [FromQuery, Range(1, int.MaxValue)] int page = 1, [FromQuery, Range(1, 100)] int pageSize = 20)
    {
        if (!TicketProtocol.TryParse(protocol, out var number)) return Missing();
        var history = await tickets.HistoryAsync(account.User, number, page, pageSize, ct);
        if (history is null) return Missing();
        return new HistoryPage(history.Items.Select(HistoryItem.From).ToArray(), page, pageSize,
            history.Total, (int)Math.Ceiling((double)history.Total / pageSize));
    }

    [HttpGet("{protocol}/solutions")]
    [ProducesResponseType<SolutionPage>(200), ProducesResponseType<ProblemDetails>(400)]
    [ProducesResponseType<ProblemDetails>(404)]
    public async Task<ActionResult<SolutionPage>> Solutions(string protocol, CancellationToken ct,
        [FromQuery, Range(1, int.MaxValue)] int page = 1, [FromQuery, Range(1, 100)] int pageSize = 20)
    {
        if (!TicketProtocol.TryParse(protocol, out var number)) return Missing();
        var solutions = await tickets.SolutionsAsync(account.User, number, page, pageSize, ct);
        if (solutions is null) return Missing();
        return new SolutionPage(solutions.Items.Select(SolutionItem.From).ToArray(), page, pageSize,
            solutions.Total, (int)Math.Ceiling((double)solutions.Total / pageSize));
    }

    private ObjectResult Missing() => ApiErrors.Result(HttpContext, 404, "RESOURCE_NOT_FOUND",
        "Chamado não encontrado.");
}
