namespace SupportFlow.Core;

public enum Role : byte { Requester = 1, Technician, Admin }

public sealed class User
{
    public long Id { get; init; }
    public required string FullName { get; set; }
    public required string Email { get; set; }
    public string PasswordHash { get; set; } = "";
    public Role Role { get; init; }
    public bool IsActive { get; set; } = true;
    public int SecurityVersion { get; set; } = 1;
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public byte[] RowVersion { get; private set; } = [];

    public void Edit(UserEdit edit, DateTime now)
    {
        if (edit.FullName is not null) FullName = edit.FullName.Trim();
        if (edit.Email is not null && Email != edit.Email.Trim())
        {
            Email = edit.Email.Trim();
            SecurityVersion++;
        }
        UpdatedAt = now;
    }

    public AdminError? SetActive(bool active, bool lastAdmin, bool hasAssignments, DateTime now)
    {
        if (IsActive == active) return null;
        if (!active && Role == Role.Admin && lastAdmin) return AdminError.LastActiveAdmin;
        if (!active && Role == Role.Technician && hasAssignments) return AdminError.TechnicianBusy;

        IsActive = active;
        if (!active) SecurityVersion++;
        UpdatedAt = now;
        return null;
    }
}

public sealed class Category
{
    public int Id { get; init; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public void Edit(CategoryEdit edit, DateTime now)
    {
        if (edit.Name is not null) Name = edit.Name.Trim();
        if (edit.HasDescription) Description = edit.Description?.Trim();
        UpdatedAt = now;
    }

    public void SetActive(bool active, DateTime now)
    {
        if (active == IsActive) return;
        IsActive = active;
        UpdatedAt = now;
    }
}
