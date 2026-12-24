using System.Data;
using Microsoft.EntityFrameworkCore;
using SupportFlow.Core;

namespace SupportFlow.Infrastructure;

public sealed partial class TicketStore(SupportFlowDb db, AttachmentStorage storage) : ITicketStore
{
    public async Task<ChangeResult> OpenAsync(User requester, int categoryId, string title, string description,
        IReadOnlyList<Upload> files, Guid? key, CancellationToken ct)
    {
        using var batch = await storage.PrepareAsync(files, requester, ct);
        // Keep the active category stable until the ticket and its event have both been written.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (requester.Role != Role.Requester || !await IsCurrentAsync(requester, ct))
            return ChangeResult.Rejected(ChangeError.Forbidden);

        var content = TicketOpening.HashContent(categoryId, title, description, files);
        if (key is Guid sent)
        {
            await db.LockOpeningAsync(requester.Id, sent, ct);
            if (await FindOpeningAsync(requester, sent, content, ct) is { } earlier) return earlier;
        }

        var category = await db.Categories.SingleOrDefaultAsync(c => c.Id == categoryId && c.IsActive, ct);
        if (category is null) return ChangeResult.Rejected(ChangeError.InvalidCategory);

        var ticket = Ticket.Open(requester, category, title, description, DateTime.UtcNow);
        ticket.RecordConversation(requester, 2, ticket.CreatedAt, opening: true, files.Count > 0);
        db.Tickets.Add(ticket);
        if (key is Guid opening)
            db.TicketOpenings.Add(new TicketOpening
            {
                RequesterId = requester.Id, Key = opening, ContentHash = content, Ticket = ticket
            });
        if (batch.Items.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            foreach (var item in batch.Items) item.TicketId = ticket.Id;
            db.TicketAttachments.AddRange(batch.Items);
        }
        await batch.CommitAsync(db, ct);
        return new ChangeResult(ticket, null);
    }

    private async Task<ChangeResult?> FindOpeningAsync(User requester, Guid key, byte[] content, CancellationToken ct)
    {
        var opening = await db.TicketOpenings.AsNoTracking()
            .Where(o => o.RequesterId == requester.Id && o.Key == key)
            .Select(o => new { o.ContentHash, o.Ticket.Protocol }).SingleOrDefaultAsync(ct);
        if (opening is null) return null;
        var original = await FindAsync(requester, opening.Protocol, ct);
        return opening.ContentHash.AsSpan().SequenceEqual(content)
            ? new ChangeResult(original, null, Repeated: true)
            : new ChangeResult(original, ChangeError.KeyReused);
    }

    private IQueryable<Ticket> VisibleTickets(User reader)
    {
        var query = db.Tickets.AsNoTracking();
        return reader.Role is Role.Admin or Role.Technician
            ? query
            : query.Where(t => t.RequesterId == reader.Id);
    }

    private Task<bool> IsCurrentAsync(User actor, CancellationToken ct) =>
        db.Users.AnyAsync(u => u.Id == actor.Id && u.IsActive && u.Role == actor.Role
            && u.SecurityVersion == actor.SecurityVersion, ct);

    // Changes and comments serialize on the same ticket before allocating the next history sequence.
    private Task<Ticket?> LockTicketAsync(long protocol, CancellationToken ct) =>
        db.Tickets
            .FromSql($"SELECT * FROM [Tickets] WITH (UPDLOCK) WHERE [Protocol] = {protocol}")
            .Include(t => t.Category).Include(t => t.Assignee).Include(t => t.Requester)
            .SingleOrDefaultAsync(ct);

    public async Task<ChangeResult> ChangeAsync(User actor, long protocol, TicketChange change, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (change.Action is TicketAction.Claimed or TicketAction.Assigned or TicketAction.Transferred or TicketAction.Reopened)
            await db.LockAccountStatusAsync(exclusive: false, ct);
        var ticket = await LockTicketAsync(protocol, ct);
        if (ticket is null || (actor.Role == Role.Requester && actor.Id != ticket.RequesterId))
            return ChangeResult.Rejected(ChangeError.NotFound);

        if (!await IsCurrentAsync(actor, ct))
            return ChangeResult.Rejected(ChangeError.Forbidden);

        User? target = null;
        if (change.Action == TicketAction.Reopened)
        {
            // Select the last author before checking activity. Earlier attempts must never take precedence.
            target = await db.TicketSolutions.Where(s => s.TicketId == ticket.Id)
                .OrderByDescending(s => s.History.SequenceNumber)
                .Select(s => s.History.Actor).FirstOrDefaultAsync(ct);
        }
        else if (change.AssigneeId is long id)
            target = await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct);
        var category = change.CategoryId is int categoryId
            ? await db.Categories.SingleOrDefaultAsync(c => c.Id == categoryId, ct) : null;
        var last = await db.TicketHistory.Where(e => e.TicketId == ticket.Id)
            .MaxAsync(e => e.SequenceNumber, ct);
        var error = ticket.Apply(actor, change, target, category, last + 1, DateTime.UtcNow);
        if (error.HasValue) return ChangeResult.Rejected(error.Value);

        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new ChangeResult(ticket, null);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ChangeResult.Rejected(ChangeError.StaleVersion);
        }
    }

    public async Task<QueueSlice> ListAsync(User reader, QueueFilter filter, CancellationToken ct)
    {
        var query = VisibleTickets(reader);
        if (filter.Status is { } status)
            query = query.Where(t => t.Status == status);
        else if (reader.Role != Role.Requester)
            query = query.Where(t => t.Status == TicketStatus.Open || t.Status == TicketStatus.InProgress);

        if (filter.Priority is { } priority) query = query.Where(t => t.Priority == priority);
        if (filter.CategoryId is { } category) query = query.Where(t => t.CategoryId == category);
        if (filter.AssigneeId is { } assignee) query = query.Where(t => t.AssigneeId == assignee);
        if (filter.RequesterId is { } requester) query = query.Where(t => t.RequesterId == requester);
        if (filter.Search is { Length: > 0 } search)
        {
            query = TicketProtocol.TryParse(search.ToUpperInvariant(), out var protocol)
                ? query.Where(t => t.Title.Contains(search) || t.Protocol == protocol)
                : query.Where(t => t.Title.Contains(search));
        }

        var total = await query.CountAsync(ct);
        var offset = (long)(filter.Page - 1) * filter.PageSize;
        if (offset >= total) return new QueueSlice([], total);
        var items = await query.OrderByDescending(t => t.Priority).ThenBy(t => t.CreatedAt)
            .ThenBy(t => t.Protocol).Skip((int)offset).Take(filter.PageSize)
            .Select(t => new QueueEntry(t.Protocol, t.Title, t.Status, t.Priority, t.CategoryId,
                t.Category.Name, t.AssigneeId, t.Assignee == null ? null : t.Assignee.FullName,
                t.CreatedAt, t.RowVersion)).ToArrayAsync(ct);
        return new QueueSlice(items, total);
    }

    public Task<Ticket?> FindAsync(User reader, long protocol, CancellationToken ct) =>
        VisibleTickets(reader).Where(t => t.Protocol == protocol)
            .Include(t => t.Category).Include(t => t.Requester).Include(t => t.Assignee)
            .SingleOrDefaultAsync(ct);

    private Task<long?> VisibleTicketIdAsync(User reader, long protocol, CancellationToken ct) =>
        VisibleTickets(reader).Where(t => t.Protocol == protocol)
            .Select(t => (long?)t.Id).SingleOrDefaultAsync(ct);

    public async Task<SolutionSlice?> SolutionsAsync(User reader, long protocol, int page, int pageSize,
        CancellationToken ct)
    {
        var ticketId = await VisibleTicketIdAsync(reader, protocol, ct);
        if (ticketId is null) return null;

        var solutions = db.TicketSolutions.AsNoTracking().Where(s => s.TicketId == ticketId.Value);
        var total = await solutions.CountAsync(ct);
        var offset = (long)(page - 1) * pageSize;
        if (offset >= total) return new SolutionSlice([], total);

        var items = await solutions.Include(s => s.History).ThenInclude(e => e.Actor)
            .OrderBy(s => s.History.SequenceNumber)
            .Skip((int)offset).Take(pageSize).ToListAsync(ct);
        return new SolutionSlice(items, total);
    }

    public async Task<HistorySlice?> HistoryAsync(User reader, long protocol, int page, int pageSize,
        CancellationToken ct)
    {
        var ticketId = await VisibleTicketIdAsync(reader, protocol, ct);
        if (ticketId is null) return null;

        var events = db.TicketHistory.AsNoTracking().Where(e => e.TicketId == ticketId.Value);
        var total = await events.CountAsync(ct);
        var offset = (long)(page - 1) * pageSize;
        if (offset >= total) return new HistorySlice([], total);

        var items = await events.Include(e => e.Actor).Include(e => e.FromAssignee).Include(e => e.ToAssignee)
            .OrderBy(e => e.SequenceNumber)
            .Skip((int)offset).Take(pageSize).ToListAsync(ct);
        return new HistorySlice(items, total);
    }
}
