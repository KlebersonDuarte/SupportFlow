using SupportFlow.Core;

namespace SupportFlow.Api.Controllers;

public sealed record HistoryPage(HistoryItem[] Items, int Page, int PageSize, int TotalCount, int TotalPages);

public sealed record HistoryItem(int SequenceNumber, TicketAction Action, Person Actor,
    TicketStatus? FromStatus, TicketStatus? ToStatus, CategoryInfo? FromCategory, CategoryInfo? ToCategory,
    Priority? FromPriority, Priority? ToPriority, Person? FromAssignee, Person? ToAssignee,
    string? Reason, DateTime CreatedAt)
{
    public static HistoryItem From(TicketEvent item) => new(
        item.SequenceNumber, item.Action, new Person(item.ActorId, item.Actor.FullName),
        item.FromStatus, item.ToStatus,
        Snapshot(item.FromCategoryId, item.FromCategoryName),
        Snapshot(item.ToCategoryId, item.ToCategoryName),
        item.FromPriority, item.ToPriority, PersonFrom(item.FromAssignee), PersonFrom(item.ToAssignee),
        item.Reason, DateTime.SpecifyKind(item.CreatedAt, DateTimeKind.Utc));

    private static Person? PersonFrom(User? user) => user is null ? null : new(user.Id, user.FullName);

    private static CategoryInfo? Snapshot(int? id, string? name) =>
        id.HasValue && name is not null ? new CategoryInfo(id.Value, name) : null;
}
