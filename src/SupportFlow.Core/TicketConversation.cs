namespace SupportFlow.Core;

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
    public long TicketId { get; init; }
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
