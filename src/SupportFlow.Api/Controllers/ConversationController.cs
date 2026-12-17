using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupportFlow.Core;

namespace SupportFlow.Api.Controllers;

public sealed class CommentRequest
{
    [Required(ErrorMessage = "O campo comentário é obrigatório.")]
    [MaxLength(TicketComment.MaxLength, ErrorMessage = "O campo comentário aceita até 4000 caracteres.")]
    public required string Content { get; init; }
}

public sealed record AttachmentItem(long Id, long? CommentId, string OriginalFileName, string ContentType,
    long SizeBytes, Person UploadedBy, DateTime CreatedAt)
{
    public static AttachmentItem From(TicketAttachment item) => new(item.Id, item.CommentId,
        item.OriginalFileName, item.ContentType, item.SizeBytes, new(item.UploadedById, item.UploadedBy.FullName),
        DateTime.SpecifyKind(item.CreatedAt, DateTimeKind.Utc));
}

public sealed record CommentItem(long Id, Person Author, string Content, AttachmentItem[] Attachments, DateTime CreatedAt)
{
    public static CommentItem From(TicketComment item) => new(item.Id, new(item.AuthorId, item.Author.FullName),
        item.Body, item.Attachments.OrderBy(a => a.Id).Select(AttachmentItem.From).ToArray(),
        DateTime.SpecifyKind(item.CreatedAt, DateTimeKind.Utc));
}

public sealed record CommentPage(CommentItem[] Items, int Page, int PageSize, int TotalCount, int TotalPages);
public sealed record AttachmentPage(AttachmentItem[] Items, int Page, int PageSize, int TotalCount, int TotalPages);

[ApiController, Authorize, Route("api/v1/tickets/{protocol}")]
[ProducesResponseType<ProblemDetails>(401), ProducesResponseType<ProblemDetails>(404)]
public sealed class ConversationController(ITicketStore tickets, CurrentAccount account) : ControllerBase
{
    [HttpPost("comments"), Consumes("application/json")]
    [ProducesResponseType<CommentItem>(201)]
    [ProducesResponseType<ProblemDetails>(400), ProducesResponseType<ProblemDetails>(403)]
    [ProducesResponseType<ProblemDetails>(409), ProducesResponseType<ProblemDetails>(413)]
    [ProducesResponseType<ProblemDetails>(415), ProducesResponseType<ProblemDetails>(422)]
    public Task<ActionResult<CommentItem>> Comment(string protocol, CommentRequest request, CancellationToken ct) =>
        PostComment(protocol, request, false, ct);

    [HttpPost("comments"), Consumes("multipart/form-data"), ApiExplorerSettings(IgnoreApi = true)]
    public Task<ActionResult<CommentItem>> CommentWithFiles(string protocol, [FromForm] CommentRequest request,
        CancellationToken ct) => PostComment(protocol, request, true, ct);

    private async Task<ActionResult<CommentItem>> PostComment(string protocol, CommentRequest request,
        bool multipart, CancellationToken ct)
    {
        if (!TicketProtocol.TryParse(protocol, out var number)) return Missing();
        IReadOnlyList<Upload> files = [];
        if (multipart)
        {
            var ticket = await tickets.FindAsync(account.User, number, ct);
            if (ticket is null) return Missing();
            if (ticket.CommentPermission(account.User) is { } denied) return Rejected(denied);
            var input = await AttachmentInput.ReadAsync(HttpContext, ct);
            if (input.Error is not null) return input.Error;
            files = input.Files;
        }

        var result = await tickets.CommentAsync(account.User, number, request.Content, files, ct);
        if (result.Error is { } error) return Rejected(error);
        return StatusCode(201, CommentItem.From(result.Comment!));
    }

    [HttpGet("comments")]
    [ProducesResponseType<CommentPage>(200), ProducesResponseType<ProblemDetails>(400)]
    public async Task<ActionResult<CommentPage>> Comments(string protocol, CancellationToken ct,
        [FromQuery, Range(1, int.MaxValue)] int page = 1, [FromQuery, Range(1, 100)] int pageSize = 20)
    {
        if (!TicketProtocol.TryParse(protocol, out var number)) return Missing();
        var result = await tickets.CommentsAsync(account.User, number, page, pageSize, ct);
        if (result is null) return Missing();
        return new CommentPage(result.Items.Select(CommentItem.From).ToArray(), page, pageSize, result.Total,
            (int)Math.Ceiling((double)result.Total / pageSize));
    }

    [HttpGet("attachments")]
    [ProducesResponseType<AttachmentPage>(200), ProducesResponseType<ProblemDetails>(400)]
    public async Task<ActionResult<AttachmentPage>> Attachments(string protocol, CancellationToken ct,
        [FromQuery, Range(1, int.MaxValue)] int page = 1, [FromQuery, Range(1, 100)] int pageSize = 20)
    {
        if (!TicketProtocol.TryParse(protocol, out var number)) return Missing();
        var result = await tickets.AttachmentsAsync(account.User, number, page, pageSize, ct);
        if (result is null) return Missing();
        return new AttachmentPage(result.Items.Select(AttachmentItem.From).ToArray(), page, pageSize, result.Total,
            (int)Math.Ceiling((double)result.Total / pageSize));
    }

    [HttpGet("attachments/{id:long}")]
    [ProducesResponseType(typeof(FileStreamResult), 200, "image/png", "image/jpeg", "application/pdf")]
    public async Task<IActionResult> Download(string protocol, long id, CancellationToken ct)
    {
        if (id < 1 || !TicketProtocol.TryParse(protocol, out var number)) return Missing();
        var download = await tickets.DownloadAsync(account.User, number, id, ct);
        if (download is null) return Missing();
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(download.Content, download.ContentType, download.Name);
    }

    private ObjectResult Rejected(ChangeError error) => error switch
    {
        ChangeError.NotFound => Missing(),
        ChangeError.Forbidden => ApiErrors.Result(HttpContext, 403, "FORBIDDEN", "Você não pode comentar neste chamado."),
        ChangeError.InvalidState => ApiErrors.Result(HttpContext, 409, "INVALID_TICKET_STATE",
            "O estado atual do chamado não permite comentários."),
        _ => ApiErrors.Result(HttpContext, 400, "VALIDATION_ERROR", "Verifique o comentário informado.")
    };

    private ObjectResult Missing() => ApiErrors.Result(HttpContext, 404, "RESOURCE_NOT_FOUND",
        "Recurso não encontrado.");
}
