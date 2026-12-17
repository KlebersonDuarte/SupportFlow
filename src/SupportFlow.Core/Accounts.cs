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
}

public sealed class Category
{
    public int Id { get; init; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
