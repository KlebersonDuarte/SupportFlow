using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SupportFlow.Infrastructure;
using Testcontainers.MsSql;

namespace SupportFlow.IntegrationTests;

[CollectionDefinition("api")]
public sealed class ApiCollection : ICollectionFixture<ApiFixture>;

public class ApiFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    protected virtual string DatabaseName => "SupportFlowTests";
    private readonly MsSqlContainer? sql;
    private readonly string? composePassword = Environment.GetEnvironmentVariable("SUPPORTFLOW_TEST_SQL_PASSWORD");

    public ApiFixture()
    {
        if (string.IsNullOrEmpty(composePassword))
            sql = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
    }
    public string Password { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    public string Key { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    public string StoragePath { get; } = Directory.CreateTempSubdirectory("SupportFlowTests-").FullName;

    public Task InitializeAsync() => sql?.StartAsync() ?? Task.CompletedTask;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var connection = sql is not null
            ? new SqlConnectionStringBuilder(sql.GetConnectionString())
            : new SqlConnectionStringBuilder
            {
                DataSource = "test-sql", UserID = "sa", Password = composePassword!, TrustServerCertificate = true
            };
        connection.InitialCatalog = DatabaseName;
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:SupportFlow"] = connection.ConnectionString,
            ["Attachments:Directory"] = StoragePath,
            ["Seed:Password"] = Password,
            ["Jwt:Key"] = Key
        }));
    }

    public HttpClient Client() => CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
    });

    public async Task<HttpClient> Login(string name = "ana")
    {
        var client = Client();
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = name + "@example.com", password = Password
        });
        response.EnsureSuccessStatusCode();
        var login = await response.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            login.GetProperty("accessToken").GetString());
        return client;
    }

    public async Task WithDb(Func<SupportFlowDb, Task> action)
    {
        using var scope = Services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<SupportFlowDb>());
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        if (sql is not null) await sql.DisposeAsync();
        Directory.Delete(StoragePath, recursive: true);
    }
}
