using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SupportFlow.Core;
using SupportFlow.Infrastructure;

namespace SupportFlow.Api;

internal static class DevelopmentSeed
{
    public static async Task InitializeAsync(IServiceProvider services, string password)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SupportFlowDb>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
        await db.Database.MigrateAsync();

        (string Name, string Email, Role Role)[] accounts =
        [
            ("Ana Lima", "ana@example.com", Role.Requester),
            ("Bruno Dias", "bruno@example.com", Role.Requester),
            ("Carlos Silva", "carlos@example.com", Role.Technician),
            ("Lia Costa", "lia@example.com", Role.Technician),
            ("Marina Reis", "marina@example.com", Role.Admin)
        ];
        foreach (var (name, email, role) in accounts)
        {
            if (await db.Users.AnyAsync(u => u.Email == email)) continue;
            var user = new User { Email = email, FullName = name, Role = role };
            user.PasswordHash = hasher.HashPassword(user, password);
            db.Users.Add(user);
        }

        if (!await db.Categories.AnyAsync())
        {
            string[] names = ["Acesso e permissões", "Equipamentos", "Rede", "Software", "Outros"];
            db.Categories.AddRange(names.Select(name => new Category { Name = name }));
            db.Categories.Add(new Category { Name = "Demonstração inativa", IsActive = false });
        }
        await db.SaveChangesAsync();
    }
}
