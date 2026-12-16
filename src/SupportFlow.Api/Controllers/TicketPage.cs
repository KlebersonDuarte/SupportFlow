using System.ComponentModel.DataAnnotations;
using SupportFlow.Core;

namespace SupportFlow.Api.Controllers;

public sealed class QueueRequest
{
    public TicketStatus? Status { get; init; }
    public Priority? Priority { get; init; }
    [Range(1, int.MaxValue)] public int? CategoryId { get; init; }
    [Range(1L, long.MaxValue)] public long? AssigneeId { get; init; }
    [Range(1L, long.MaxValue)] public long? RequesterId { get; init; }
    [MaxLength(Ticket.MaxTitleLength)] public string? Search { get; init; }
    [Range(1, int.MaxValue)] public int Page { get; init; } = 1;
    [Range(1, 100)] public int PageSize { get; init; } = 20;

    public QueueFilter ToFilter() => new(Status, Priority, CategoryId, AssigneeId, RequesterId,
        Search?.Trim(), Page, PageSize);
}

public sealed record TicketSummary(string Protocol, string Title, TicketStatus Status, Priority Priority,
    CategoryInfo Category, Person? Assignee, DateTime CreatedAt, byte[] RowVersion)
{
    public static TicketSummary From(QueueEntry item) => new(TicketProtocol.Format(item.Protocol),
        item.Title, item.Status, item.Priority, new(item.CategoryId, item.CategoryName),
        item.AssigneeId is long id ? new Person(id, item.AssigneeName!) : null,
        DateTime.SpecifyKind(item.CreatedAt, DateTimeKind.Utc), item.RowVersion);
}

public sealed record TicketPage(TicketSummary[] Items, int Page, int PageSize, int TotalCount, int TotalPages);
