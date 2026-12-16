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

    private IQueryable<Ticket> VisibleTickets(User reader, long protocol)
    {
        var query = db.Tickets.AsNoTracking().Where(t => t.Protocol == protocol);
        return reader.Role is Role.Admin or Role.Technician
            ? query
            : query.Where(t => t.RequesterId == reader.Id);
    }

    public Task<Ticket?> FindAsync(User reader, long protocol, CancellationToken ct) =>
        VisibleTickets(reader, protocol)
            .Include(t => t.Category).Include(t => t.Requester).Include(t => t.Assignee)
            .SingleOrDefaultAsync(ct);

    public async Task<HistorySlice?> HistoryAsync(User reader, long protocol, int page, int pageSize,
        CancellationToken ct)
    {
        var ticketId = await VisibleTickets(reader, protocol).Select(t => (long?)t.Id).SingleOrDefaultAsync(ct);
        if (ticketId is null) return null;

        var events = db.TicketHistory.AsNoTracking().Where(e => e.TicketId == ticketId.Value);
        var total = await events.CountAsync(ct);
        var offset = (long)(page - 1) * pageSize;
        if (offset >= total) return new HistorySlice([], total);

        var items = await events.Include(e => e.Actor).OrderBy(e => e.SequenceNumber)
            .Skip((int)offset).Take(pageSize).ToListAsync(ct);
        return new HistorySlice(items, total);
    }
}
