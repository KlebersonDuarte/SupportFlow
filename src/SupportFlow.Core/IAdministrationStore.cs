namespace SupportFlow.Core;

public enum AdminError
{
    NotFound, DuplicateEmail, DuplicateCategory, LastActiveAdmin, TechnicianBusy, InvalidSession, Conflict
}

public sealed record AdminResult<T>(T? Value, AdminError? Error = null) where T : class
{
    public static AdminResult<T> Rejected(AdminError error) => new(null, error);
}

public sealed record AdminPage<T>(IReadOnlyList<T> Items, int Total);
public sealed record UserEdit(string? FullName, string? Email);
public sealed record CategoryEdit(string? Name, bool HasDescription, string? Description);

public interface IAdministrationStore
{
    Task<AdminPage<User>> UsersAsync(int page, int pageSize, CancellationToken ct);
    Task<User?> UserAsync(long id, CancellationToken ct);
    Task<AdminResult<User>> CreateUserAsync(User admin, User user, CancellationToken ct);
    Task<AdminResult<User>> EditUserAsync(User admin, long id, UserEdit edit, CancellationToken ct);
    Task<AdminResult<User>> SetUserActiveAsync(User admin, long id, bool active, CancellationToken ct);
    Task<AdminPage<Category>> CategoriesAsync(int page, int pageSize, CancellationToken ct);
    Task<AdminResult<Category>> CreateCategoryAsync(User admin, Category category, CancellationToken ct);
    Task<AdminResult<Category>> EditCategoryAsync(User admin, int id, CategoryEdit edit, CancellationToken ct);
    Task<AdminResult<Category>> SetCategoryActiveAsync(User admin, int id, bool active, CancellationToken ct);
    Task<bool> LogoutAsync(User user, CancellationToken ct);
}
