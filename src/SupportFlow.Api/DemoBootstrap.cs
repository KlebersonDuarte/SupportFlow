using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SupportFlow.Core;
using SupportFlow.Infrastructure;

namespace SupportFlow.Api;

internal static class DemoBootstrap
{
    public static async Task RunAsync(IConfiguration config)
    {
        var password = config["Bootstrap:AdminPassword"];
        if (string.IsNullOrWhiteSpace(password) || password.Trim().Length < 24)
            throw new InvalidOperationException("Gere uma senha inicial exclusiva de pelo menos 24 caracteres.");

        var settings = new SqlConnectionStringBuilder(config["Bootstrap:ConnectionString"]
            ?? throw new InvalidOperationException("Configure Bootstrap__ConnectionString."));
        if (!string.Equals(settings.InitialCatalog, "SupportFlow", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Use o banco de demonstração SupportFlow.");

        await using var connection = new SqlConnection(settings.ConnectionString);
        var token = config["Bootstrap:SqlAccessToken"];
        var clientId = config["Bootstrap:RuntimeClientId"];
        var local = string.IsNullOrEmpty(token) && string.IsNullOrEmpty(clientId);
        if (!local)
        {
            if (string.IsNullOrEmpty(token) || !Guid.TryParse(clientId, out _) || settings.TrustServerCertificate
                || !settings.DataSource.EndsWith(".database.windows.net", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Verifique o servidor, token e identidade da demonstração.");
            connection.AccessToken = token;
        }

        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SupportFlowDb>().UseSqlServer(connection).Options;
        await using var db = new SupportFlowDb(options);
        await db.Database.MigrateAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (local)
        {
            await db.Database.ExecuteSqlRawAsync("""
                IF DATABASE_PRINCIPAL_ID(N'supportflow_app') IS NULL
                    CREATE USER [supportflow_app] FOR LOGIN [supportflow_app];
                """);
        }
        else
        {
            // For a managed identity Azure SQL expects the client ID, not the object ID.
            var id = Guid.Parse(clientId!);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @sid binary(16) = CONVERT(binary(16), {id});
                IF DATABASE_PRINCIPAL_ID(N'supportflow_app') IS NULL
                BEGIN
                    DECLARE @create nvarchar(256) = N'CREATE USER [supportflow_app] WITH SID = '
                        + CONVERT(nvarchar(34), @sid, 1) + N', TYPE = E';
                    EXEC sys.sp_executesql @create;
                END
                ELSE IF NOT EXISTS (SELECT 1 FROM sys.database_principals
                    WHERE name = N'supportflow_app' AND sid = @sid AND type = 'E')
                    THROW 51001, 'Unexpected runtime identity', 1;
                """);
        }

        await db.Database.ExecuteSqlRawAsync("""
            GRANT SELECT, INSERT, UPDATE ON dbo.Users TO supportflow_app;
            GRANT SELECT, INSERT, UPDATE ON dbo.Categories TO supportflow_app;
            GRANT SELECT, INSERT, UPDATE ON dbo.Tickets TO supportflow_app;
            GRANT SELECT, INSERT ON dbo.TicketHistory TO supportflow_app;
            GRANT SELECT, INSERT ON dbo.TicketSolutions TO supportflow_app;
            GRANT SELECT, INSERT ON dbo.TicketComments TO supportflow_app;
            GRANT SELECT, INSERT ON dbo.TicketAttachments TO supportflow_app;
            GRANT SELECT, INSERT ON dbo.TicketOpenings TO supportflow_app;
            GRANT UPDATE ON OBJECT::dbo.TicketProtocols TO supportflow_app;
            """);

        if (!await db.Users.AnyAsync())
        {
            var admin = new User { FullName = "Demo Admin", Email = "admin@example.com", Role = Role.Admin };
            admin.PasswordHash = new PasswordHasher<User>().HashPassword(admin, password);
            db.Users.Add(admin);
            await db.SaveChangesAsync();
        }
        await transaction.CommitAsync();
        Console.WriteLine("Banco preparado. Credenciais existentes foram preservadas.");
    }
}
