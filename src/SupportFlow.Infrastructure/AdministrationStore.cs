using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SupportFlow.Core;

namespace SupportFlow.Infrastructure;

public sealed class AdministrationStore(SupportFlowDb db) : IAdministrationStore
{
    public Task<AdminPage<User>> UsersAsync(int page, int pageSize, CancellationToken ct) =>
        PageAsync(db.Users.AsNoTracking().OrderBy(u => u.Id), page, pageSize, ct);

    public Task<User?> UserAsync(long id, CancellationToken ct) =>
        db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, ct);

    public Task<AdminPage<Category>> CategoriesAsync(int page, int pageSize, CancellationToken ct) =>
        PageAsync(db.Categories.AsNoTracking().OrderBy(c => c.Name).ThenBy(c => c.Id), page, pageSize, ct);

    private static async Task<AdminPage<T>> PageAsync<T>(IOrderedQueryable<T> query, int page, int pageSize,
        CancellationToken ct)
    {
        var total = await query.CountAsync(ct);
        var offset = (long)(page - 1) * pageSize;
        if (offset >= total) return new([], total);
        return new(await query.Skip((int)offset).Take(pageSize).ToListAsync(ct), total);
    }

    public Task<AdminResult<User>> CreateUserAsync(User admin, User user, CancellationToken ct) =>
        WriteAsync<User>(admin, () =>
        {
            db.Users.Add(user);
            return Task.FromResult(new AdminResult<User>(user));
        }, ct);

    public Task<AdminResult<User>> EditUserAsync(User admin, long id, UserEdit edit, CancellationToken ct) =>
        WriteAsync<User>(admin, async () =>
        {
            var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct);
            if (user is null) return AdminResult<User>.Rejected(AdminError.NotFound);
            user.Edit(edit, DateTime.UtcNow);
            return new(user);
        }, ct);

    public Task<AdminResult<User>> SetUserActiveAsync(User admin, long id, bool active, CancellationToken ct) =>
        WriteAsync<User>(admin, async () =>
        {
            var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct);
            if (user is null) return AdminResult<User>.Rejected(AdminError.NotFound);
            if (active == user.IsActive) return new(user);

            var lastAdmin = !active && user.Role == Role.Admin &&
                !await db.Users.AnyAsync(u => u.Id != id && u.IsActive && u.Role == Role.Admin, ct);
            var busy = !active && user.Role == Role.Technician &&
                await db.Tickets.AnyAsync(t => t.AssigneeId == id && t.Status == TicketStatus.InProgress, ct);
            var error = user.SetActive(active, lastAdmin, busy, DateTime.UtcNow);
            return error.HasValue ? AdminResult<User>.Rejected(error.Value) : new(user);
        }, ct);

    public Task<AdminResult<Category>> CreateCategoryAsync(User admin, Category category, CancellationToken ct) =>
        WriteAsync<Category>(admin, () =>
        {
            db.Categories.Add(category);
            return Task.FromResult(new AdminResult<Category>(category));
        }, ct);

    public Task<AdminResult<Category>> EditCategoryAsync(User admin, int id, CategoryEdit edit, CancellationToken ct) =>
        WriteAsync<Category>(admin, async () =>
        {
            var category = await db.Categories.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (category is null) return AdminResult<Category>.Rejected(AdminError.NotFound);
            category.Edit(edit, DateTime.UtcNow);
            return new(category);
        }, ct);

    public Task<AdminResult<Category>> SetCategoryActiveAsync(User admin, int id, bool active, CancellationToken ct) =>
        WriteAsync<Category>(admin, async () =>
        {
            var category = await db.Categories.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (category is null) return AdminResult<Category>.Rejected(AdminError.NotFound);
            category.SetActive(active, DateTime.UtcNow);
            return new(category);
        }, ct);

    public async Task<bool> LogoutAsync(User user, CancellationToken ct) =>
        await db.Users.Where(u => u.Id == user.Id && u.IsActive && u.SecurityVersion == user.SecurityVersion)
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.SecurityVersion, u => u.SecurityVersion + 1)
                .SetProperty(u => u.UpdatedAt, DateTime.UtcNow), ct) == 1;

    private async Task<AdminResult<T>> WriteAsync<T>(User admin, Func<Task<AdminResult<T>>> change,
        CancellationToken ct) where T : class
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.LockAccountStatusAsync(exclusive: true, ct);
        // Authentication may have loaded the administrator before a concurrent change committed.
        db.Entry(admin).State = EntityState.Detached;
        if (!await db.Users.AnyAsync(u => u.Id == admin.Id && u.Role == Role.Admin && u.IsActive
                && u.SecurityVersion == admin.SecurityVersion, ct))
            return AdminResult<T>.Rejected(AdminError.InvalidSession);

        var result = await change();
        if (result.Error is not null) return result;
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return result;
        }
        catch (DbUpdateConcurrencyException)
        {
            return AdminResult<T>.Rejected(AdminError.Conflict);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            return AdminResult<T>.Rejected(typeof(T) == typeof(User)
                ? AdminError.DuplicateEmail : AdminError.DuplicateCategory);
        }
    }
}
