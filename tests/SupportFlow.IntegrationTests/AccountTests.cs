using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace SupportFlow.IntegrationTests;

[Collection("api")]
public class AccountTests(ApiFixture api)
{
    [Fact]
    public async Task Swagger_documents_login_and_bearer_authentication()
    {
        using var client = api.Client();
        var spec = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");
        Assert.True(spec.GetProperty("paths").TryGetProperty("/api/v1/auth/login", out _));
        Assert.True(spec.GetProperty("components").GetProperty("securitySchemes").TryGetProperty("Bearer", out _));
    }

    [Fact]
    public async Task Login_identifies_account_and_categories_include_only_active_entries()
    {
        using var client = await api.Login();
        var profile = await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/me");
        Assert.Equal("ana@example.com", profile.GetProperty("email").GetString());
        Assert.Equal("Requester", profile.GetProperty("role").GetString());
        Assert.False(profile.TryGetProperty("passwordHash", out _));
        Assert.False(profile.TryGetProperty("securityVersion", out _));
        var categories = await client.GetFromJsonAsync<JsonElement[]>("/api/v1/categories");
        Assert.Equal(5, categories!.Length);
        Assert.DoesNotContain(categories, c => c.GetProperty("name").GetString() == "Demonstração inativa");
    }

    [Fact]
    public async Task Bad_credentials_and_missing_token_use_problem_details()
    {
        using var client = api.Client();
        var badLogin = await client.PostAsJsonAsync("/api/v1/auth/login",
            new { email = "ana@example.com", password = "wrong" });
        Assert.Equal(HttpStatusCode.Unauthorized, badLogin.StatusCode);
        var missing = await client.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Equal("application/problem+json", missing.Content.Headers.ContentType?.MediaType);
        var problem = await missing.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("INVALID_TOKEN", problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Deactivation_blocks_current_token_and_reactivation_does_not_revive_it()
    {
        using var client = await api.Login("bruno");
        await api.WithDb(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.Email == "bruno@example.com");
            user.IsActive = false;
            await db.SaveChangesAsync();
            try
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
            }
            finally
            {
                user.IsActive = true;
                user.SecurityVersion++;
                await db.SaveChangesAsync();
            }
        });
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/categories")).StatusCode);
        using var fresh = await api.Login("bruno");
        Assert.Equal(HttpStatusCode.OK, (await fresh.GetAsync("/api/v1/auth/me")).StatusCode);
    }
}
