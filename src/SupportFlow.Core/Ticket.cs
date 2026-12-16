namespace SupportFlow.Core;

public enum TicketStatus : byte { Open = 1, InProgress, Resolved, Closed, Cancelled }
public enum Priority : byte { Normal = 1, High }
public enum TicketAction : byte
{
    Created = 1, Claimed, Assigned, Transferred, ReturnedToQueue, CategoryChanged, PriorityChanged,
    Resolved, Confirmed, Reopened, Cancelled, AdministrativelyClosed, Commented, AttachmentsAdded
}

public sealed partial class Ticket
{
    public const int MaxTitleLength = 150;
    public const int MaxDescriptionLength = 4000;

    private Ticket() { }

    public long Id { get; private set; }
    public long Protocol { get; private set; }
    public string Title { get; private set; } = "";
    public string Description { get; private set; } = "";
    public TicketStatus Status { get; private set; } = TicketStatus.Open;
    public Priority Priority { get; private set; } = Priority.Normal;
    public int CategoryId { get; private set; }
    public Category Category { get; private set; } = null!;
    public long RequesterId { get; private set; }
    public User Requester { get; private set; } = null!;
    public long? AssigneeId { get; private set; }
    public User? Assignee { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public DateTime? ClosedAt { get; private set; }
    public byte[] RowVersion { get; private set; } = [];
    public List<TicketEvent> History { get; } = [];

    public static Ticket Open(User requester, Category category, string title, string description, DateTime now)
    {
        if (!requester.IsActive || requester.Role != Role.Requester || !category.IsActive)
            throw new InvalidOperationException("Solicitante ou categoria indisponível.");

        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(title.Length, MaxTitleLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(description.Length, MaxDescriptionLength);

        var ticket = new Ticket
        {
            Requester = requester, RequesterId = requester.Id,
            Category = category, CategoryId = category.Id,
            Title = title.Trim(), Description = description.Trim(),
            CreatedAt = now, UpdatedAt = now
        };
        ticket.History.Add(new TicketEvent
        {
            SequenceNumber = 1, ActorId = requester.Id, Action = TicketAction.Created,
            ToStatus = ticket.Status, ToPriority = ticket.Priority,
            ToCategoryId = category.Id, ToCategoryName = category.Name, CreatedAt = now
        });
        return ticket;
    }
}

public sealed class TicketEvent
{
    public long Id { get; init; }
    public long TicketId { get; init; }
    public long ActorId { get; init; }
    public User Actor { get; init; } = null!;
    public int SequenceNumber { get; init; }
    public TicketAction Action { get; init; }
    public TicketStatus? FromStatus { get; init; }
    public TicketStatus? ToStatus { get; init; }
    public long? FromAssigneeId { get; init; }
    public User? FromAssignee { get; init; }
    public long? ToAssigneeId { get; init; }
    public User? ToAssignee { get; init; }
    public int? FromCategoryId { get; init; }
    public int? ToCategoryId { get; init; }
    public string? FromCategoryName { get; init; }
    public string? ToCategoryName { get; init; }
    public Priority? FromPriority { get; init; }
    public Priority? ToPriority { get; init; }
    public string? Reason { get; init; }
    public TicketSolution? Solution { get; init; }
    public DateTime CreatedAt { get; init; }
}
