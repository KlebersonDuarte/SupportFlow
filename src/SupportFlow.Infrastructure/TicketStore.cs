using System.Data;
using Microsoft.EntityFrameworkCore;
using SupportFlow.Core;

namespace SupportFlow.Infrastructure;

public sealed class TicketStore(SupportFlowDb db) : ITicketStore
{
    public async Task<Ticket?> OpenAsync(User requester, int categoryId, string title, string description,
        CancellationToken ct)
    {
        // Keep the active category stable until the ticket and its event have both been written.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var category = await db.Categories.SingleOrDefaultAsync(c => c.Id == categoryId && c.IsActive, ct);
        if (category is null) return null;

        var ticket = Ticket.Open(requester, category, title, description, DateTime.UtcNow);
        db.Tickets.Add(ticket);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ticket;
    }
}
