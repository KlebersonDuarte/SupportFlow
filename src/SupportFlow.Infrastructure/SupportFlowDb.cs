using Microsoft.EntityFrameworkCore;
using SupportFlow.Core;

namespace SupportFlow.Infrastructure;

public sealed class SupportFlowDb(DbContextOptions<SupportFlowDb> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Ticket> Tickets => Set<Ticket>();
    public DbSet<TicketOpening> TicketOpenings => Set<TicketOpening>();
    public DbSet<TicketEvent> TicketHistory => Set<TicketEvent>();
    public DbSet<TicketSolution> TicketSolutions => Set<TicketSolution>();
    public DbSet<TicketComment> TicketComments => Set<TicketComment>();
    public DbSet<TicketAttachment> TicketAttachments => Set<TicketAttachment>();

    // Take this before any row locks. Assignments can run in parallel, deactivation needs a stable set.
    internal Task LockAccountStatusAsync(bool exclusive, CancellationToken ct)
    {
        var mode = exclusive ? "Exclusive" : "Shared";
        return Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource = N'SupportFlow.AccountStatus',
                @LockMode = {mode}, @LockOwner = N'Transaction', @LockTimeout = 10000;
            IF @result < 0 THROW 51000, 'Account status lock unavailable', 1;
            """, ct);
    }

    internal Task LockOpeningAsync(long requesterId, Guid key, CancellationToken ct)
    {
        var resource = $"SupportFlow.TicketOpening.{requesterId}.{key:N}";
        return Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource = {resource},
                @LockMode = 'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 10000;
            IF @result < 0 THROW 51000, 'Ticket opening lock unavailable', 1;
            """, ct);
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        var users = model.Entity<User>();
        users.Property(u => u.FullName).HasMaxLength(150);
        users.Property(u => u.Email).HasMaxLength(254);
        users.Property(u => u.PasswordHash).HasMaxLength(512);
        users.Property(u => u.RowVersion).IsRowVersion();
        users.HasIndex(u => u.Email).IsUnique();
        users.ToTable(t => t.HasCheckConstraint("CK_Users_Role", "[Role] IN (1,2,3)"));

        var categories = model.Entity<Category>();
        categories.Property(c => c.Name).HasMaxLength(100);
        categories.Property(c => c.Description).HasMaxLength(300);
        categories.HasIndex(c => c.Name).IsUnique();

        model.HasSequence<long>("TicketProtocols");
        var tickets = model.Entity<Ticket>();
        tickets.Property(t => t.Protocol).HasDefaultValueSql("NEXT VALUE FOR [TicketProtocols]");
        tickets.HasIndex(t => t.Protocol).IsUnique();
        tickets.Property(t => t.Title).HasMaxLength(Ticket.MaxTitleLength);
        tickets.Property(t => t.Description).HasMaxLength(Ticket.MaxDescriptionLength);
        tickets.Property(t => t.RowVersion).IsRowVersion();
        tickets.HasOne(t => t.Requester).WithMany().HasForeignKey(t => t.RequesterId);
        tickets.HasOne(t => t.Assignee).WithMany().HasForeignKey(t => t.AssigneeId);
        tickets.HasOne(t => t.Category).WithMany().HasForeignKey(t => t.CategoryId);
        tickets.HasMany(t => t.History).WithOne().HasForeignKey(e => e.TicketId);
        tickets.ToTable(t =>
        {
            t.HasCheckConstraint("CK_Tickets_Status", "[Status] BETWEEN 1 AND 5");
            t.HasCheckConstraint("CK_Tickets_Priority", "[Priority] IN (1,2)");
            t.HasCheckConstraint("CK_Tickets_Assignee",
                "([Status] = 2 AND AssigneeId IS NOT NULL) OR ([Status] <> 2 AND AssigneeId IS NULL)");
        });

        var openings = model.Entity<TicketOpening>();
        openings.HasKey(o => new { o.RequesterId, o.Key });
        openings.Property(o => o.ContentHash).HasColumnType("binary(32)");
        openings.HasOne<User>().WithMany().HasForeignKey(o => o.RequesterId);
        openings.HasOne(o => o.Ticket).WithOne().HasForeignKey<TicketOpening>(o => o.TicketId);

        var history = model.Entity<TicketEvent>();
        history.HasIndex(e => new { e.TicketId, e.SequenceNumber }).IsUnique();
        history.Property(e => e.FromCategoryName).HasMaxLength(100);
        history.Property(e => e.ToCategoryName).HasMaxLength(100);
        history.Property(e => e.Reason).HasMaxLength(1000);
        history.HasOne(e => e.Actor).WithMany().HasForeignKey(e => e.ActorId);
        history.HasOne(e => e.FromAssignee).WithMany().HasForeignKey(e => e.FromAssigneeId);
        history.HasOne(e => e.ToAssignee).WithMany().HasForeignKey(e => e.ToAssigneeId);
        history.HasOne<Category>().WithMany().HasForeignKey(e => e.FromCategoryId);
        history.HasOne<Category>().WithMany().HasForeignKey(e => e.ToCategoryId);

        var solutions = model.Entity<TicketSolution>();
        solutions.Property(s => s.Content).HasMaxLength(TicketSolution.MaxLength);
        solutions.HasIndex(s => s.HistoryId).IsUnique();
        solutions.HasOne<Ticket>().WithMany().HasForeignKey(s => s.TicketId);
        solutions.HasOne(s => s.History).WithOne(e => e.Solution)
            .HasForeignKey<TicketSolution>(s => new { s.TicketId, s.HistoryId })
            .HasPrincipalKey<TicketEvent>(e => new { e.TicketId, e.Id });

        var comments = model.Entity<TicketComment>();
        comments.Property(c => c.Body).HasMaxLength(TicketComment.MaxLength);
        comments.HasOne<Ticket>().WithMany().HasForeignKey(c => c.TicketId);
        comments.HasOne(c => c.Author).WithMany().HasForeignKey(c => c.AuthorId);
        comments.HasIndex(c => new { c.TicketId, c.CreatedAt, c.Id });

        var attachments = model.Entity<TicketAttachment>();
        attachments.Property(a => a.OriginalFileName).HasMaxLength(255);
        attachments.Property(a => a.ContentType).HasMaxLength(100);
        attachments.Property(a => a.StorageKey).HasMaxLength(255);
        attachments.Property(a => a.Sha256Hash).HasColumnType("binary(32)");
        attachments.HasIndex(a => a.StorageKey).IsUnique();
        attachments.HasOne<Ticket>().WithMany().HasForeignKey(a => a.TicketId);
        attachments.HasOne(a => a.UploadedBy).WithMany().HasForeignKey(a => a.UploadedById);
        attachments.HasOne<TicketComment>().WithMany(c => c.Attachments)
            .HasForeignKey(a => new { a.TicketId, a.CommentId })
            .HasPrincipalKey(c => new { c.TicketId, c.Id });

        foreach (var fk in model.Model.GetEntityTypes().SelectMany(t => t.GetForeignKeys()))
            fk.DeleteBehavior = DeleteBehavior.Restrict;
    }
}
