namespace SupportFlow.Core;

public sealed record Upload(string Name, string ContentType, byte[] Bytes);
public sealed record CommentResult(TicketComment? Comment, ChangeError? Error);
public sealed record ConversationPage<T>(IReadOnlyList<T> Items, int Total);
public sealed record Download(string Name, string ContentType, Stream Content);

public sealed partial class Ticket
{
    public ChangeError? CommentPermission(User actor)
    {
        if (actor.Role == Role.Requester && RequesterId != actor.Id) return ChangeError.NotFound;
        if (!actor.IsActive || actor.Role == Role.Admin) return ChangeError.Forbidden;
        if (Status is not (TicketStatus.Open or TicketStatus.InProgress)) return ChangeError.InvalidState;
        if (actor.Role == Role.Technician && AssigneeId != actor.Id) return ChangeError.Forbidden;
        return null;
    }

    public void RecordConversation(User actor, int next, DateTime now, bool opening, bool hasAttachments)
    {
        if (!opening) Record(TicketAction.Commented);
        if (hasAttachments) Record(TicketAction.AttachmentsAdded);

        void Record(TicketAction action) => History.Add(new TicketEvent
        {
            SequenceNumber = next++, ActorId = actor.Id, Action = action, CreatedAt = now,
            FromStatus = Status, ToStatus = Status, FromAssigneeId = AssigneeId, ToAssigneeId = AssigneeId,
            FromCategoryId = CategoryId, ToCategoryId = CategoryId,
            FromCategoryName = Category.Name, ToCategoryName = Category.Name,
            FromPriority = Priority, ToPriority = Priority
        });
    }
}

public sealed class TicketComment
{
    public const int MaxLength = 4000;
    public long Id { get; init; }
    public long TicketId { get; init; }
    public long AuthorId { get; init; }
    public User Author { get; init; } = null!;
    public required string Body { get; init; }
    public DateTime CreatedAt { get; init; }
    public List<TicketAttachment> Attachments { get; } = [];
}

public sealed class TicketAttachment
{
    public long Id { get; init; }
    public long TicketId { get; set; }
    public long? CommentId { get; init; }
    public long UploadedById { get; init; }
    public User UploadedBy { get; init; } = null!;
    public required string OriginalFileName { get; init; }
    public required string StorageKey { get; init; }
    public required string ContentType { get; init; }
    public long SizeBytes { get; init; }
    public required byte[] Sha256Hash { get; init; }
    public DateTime CreatedAt { get; init; }
}
