using System.Data;
using Microsoft.EntityFrameworkCore;
using SupportFlow.Core;

namespace SupportFlow.Infrastructure;

public sealed partial class TicketStore
{
    public async Task<CommentResult> CommentAsync(User actor, long protocol, string content,
        IReadOnlyList<Upload> files, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Length > TicketComment.MaxLength)
            return new(null, ChangeError.InvalidInput);

        using var batch = await storage.PrepareAsync(files, actor, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var ticket = await LockTicketAsync(protocol, ct);
        if (ticket is null) return new(null, ChangeError.NotFound);
        if (ticket.CommentPermission(actor) is { } error) return new(null, error);
        if (!await IsCurrentAsync(actor, ct)) return new(null, ChangeError.Forbidden);

        var last = await db.TicketHistory.Where(e => e.TicketId == ticket.Id).MaxAsync(e => e.SequenceNumber, ct);
        var now = DateTime.UtcNow;
        var comment = new TicketComment
        {
            TicketId = ticket.Id, Author = actor, AuthorId = actor.Id, Body = content.Trim(), CreatedAt = now
        };
        foreach (var file in batch.Items)
        {
            file.TicketId = ticket.Id;
            comment.Attachments.Add(file);
        }
        db.TicketComments.Add(comment);
        ticket.RecordConversation(actor, last + 1, now, opening: false, files.Count > 0);
        await batch.CommitAsync(db, ct);
        return new(comment, null);
    }

    public async Task<ConversationPage<TicketComment>?> CommentsAsync(User actor, long protocol, int page,
        int pageSize, CancellationToken ct)
    {
        var id = await VisibleTicketIdAsync(actor, protocol, ct);
        if (id is null) return null;
        var query = db.TicketComments.AsNoTracking().Where(c => c.TicketId == id)
            .Include(c => c.Author).Include(c => c.Attachments).ThenInclude(a => a.UploadedBy)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id);
        return await PageAsync(query, page, pageSize, ct);
    }

    public async Task<ConversationPage<TicketAttachment>?> AttachmentsAsync(User actor, long protocol, int page,
        int pageSize, CancellationToken ct)
    {
        var id = await VisibleTicketIdAsync(actor, protocol, ct);
        if (id is null) return null;
        var query = db.TicketAttachments.AsNoTracking().Where(a => a.TicketId == id)
            .Include(a => a.UploadedBy).OrderBy(a => a.CreatedAt).ThenBy(a => a.Id);
        return await PageAsync(query, page, pageSize, ct);
    }

    private static async Task<ConversationPage<T>> PageAsync<T>(IOrderedQueryable<T> query, int page,
        int pageSize, CancellationToken ct)
    {
        var total = await query.CountAsync(ct);
        var offset = (long)(page - 1) * pageSize;
        if (offset >= total) return new([], total);
        return new(await query.Skip((int)offset).Take(pageSize).ToListAsync(ct), total);
    }

    public async Task<Download?> DownloadAsync(User actor, long protocol, long id, CancellationToken ct)
    {
        var ticketId = await VisibleTicketIdAsync(actor, protocol, ct);
        if (ticketId is null) return null;
        var file = await db.TicketAttachments.AsNoTracking()
            .SingleOrDefaultAsync(a => a.TicketId == ticketId && a.Id == id, ct);
        return file is null ? null : new(file.OriginalFileName, file.ContentType, storage.Open(file.StorageKey));
    }
}
