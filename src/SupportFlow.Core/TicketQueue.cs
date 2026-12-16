namespace SupportFlow.Core;

public sealed record QueueFilter(TicketStatus? Status, Priority? Priority, int? CategoryId,
    long? AssigneeId, long? RequesterId, string? Search, int Page, int PageSize);

public sealed record QueueEntry(long Protocol, string Title, TicketStatus Status, Priority Priority,
    int CategoryId, string CategoryName, long? AssigneeId, string? AssigneeName,
    DateTime CreatedAt, byte[] RowVersion);

public sealed record QueueSlice(IReadOnlyList<QueueEntry> Items, int Total);
