namespace SupportFlow.Core;

public interface ITicketStore
{
    Task<ChangeResult> ChangeAsync(User actor, long protocol, TicketChange change, CancellationToken ct);
    Task<QueueSlice> ListAsync(User reader, QueueFilter filter, CancellationToken ct);
    Task<ChangeResult> OpenAsync(User requester, int categoryId, string title, string description,
        IReadOnlyList<Upload> files, Guid? key, CancellationToken ct);
    Task<CommentResult> CommentAsync(User actor, long protocol, string content, IReadOnlyList<Upload> files,
        CancellationToken ct);
    Task<ConversationPage<TicketComment>?> CommentsAsync(User actor, long protocol, int page, int pageSize,
        CancellationToken ct);
    Task<ConversationPage<TicketAttachment>?> AttachmentsAsync(User actor, long protocol, int page, int pageSize,
        CancellationToken ct);
    Task<Download?> DownloadAsync(User actor, long protocol, long id, CancellationToken ct);
    Task<Ticket?> FindAsync(User reader, long protocol, CancellationToken ct);
    Task<HistorySlice?> HistoryAsync(User reader, long protocol, int page, int pageSize, CancellationToken ct);
    Task<SolutionSlice?> SolutionsAsync(User reader, long protocol, int page, int pageSize, CancellationToken ct);
}

public sealed record HistorySlice(IReadOnlyList<TicketEvent> Items, int Total);
public sealed record SolutionSlice(IReadOnlyList<TicketSolution> Items, int Total);
