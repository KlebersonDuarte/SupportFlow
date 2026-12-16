namespace SupportFlow.Core;

public interface ITicketStore
{
    Task<ChangeResult> ChangeAsync(User actor, long protocol, TicketChange change, CancellationToken ct);
    Task<QueueSlice> ListAsync(User reader, QueueFilter filter, CancellationToken ct);
    Task<Ticket?> OpenAsync(User requester, int categoryId, string title, string description, CancellationToken ct);
    Task<Ticket?> FindAsync(User reader, long protocol, CancellationToken ct);
    Task<HistorySlice?> HistoryAsync(User reader, long protocol, int page, int pageSize, CancellationToken ct);
    Task<SolutionSlice?> SolutionsAsync(User reader, long protocol, int page, int pageSize, CancellationToken ct);
}

public sealed record HistorySlice(IReadOnlyList<TicketEvent> Items, int Total);
public sealed record SolutionSlice(IReadOnlyList<TicketSolution> Items, int Total);
