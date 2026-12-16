namespace SupportFlow.Core;

public interface ITicketStore
{
    Task<Ticket?> OpenAsync(User requester, int categoryId, string title, string description, CancellationToken ct);
}
