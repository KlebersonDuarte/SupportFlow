using System.Net;
using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace SupportFlow.IntegrationTests;

[Collection("api")]
public class AccountTests(ApiFixture api)
{
    [Fact]
    public async Task Signed_but_expired_token_is_rejected_and_lifetime_is_fifteen_minutes()
    {
        using var client = await api.Login();
        var handler = new JwtSecurityTokenHandler();
        var jwt = handler.ReadJwtToken(client.DefaultRequestHeaders.Authorization!.Parameter);
        Assert.Equal(TimeSpan.FromMinutes(15), jwt.ValidTo - jwt.ValidFrom);
        var expired = new JwtSecurityToken(jwt.Issuer, jwt.Audiences.Single(),
            jwt.Claims.Where(c => c.Type is "sub" or "sv" or "role"),
            DateTime.UtcNow.AddMinutes(-16), DateTime.UtcNow.AddMinutes(-1),
            new SigningCredentials(new SymmetricSecurityKey(Convert.FromBase64String(api.Key)), SecurityAlgorithms.HmacSha256));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", handler.WriteToken(expired));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Private_operations_require_authentication()
    {
        using var client = api.Client();
        foreach (var path in new[] { "auth/me", "categories", "tickets/SF-000001", "tickets/SF-000001/history",
                     "tickets/SF-000001/solutions" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/" + path)).StatusCode);
        foreach (var action in new[] { "resolve", "reopen", "confirm", "cancel", "administrative-close" })
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await client.PostAsJsonAsync("/api/v1/tickets/SF-000001/" + action, new { })).StatusCode);
        var response = await client.PostAsJsonAsync("/api/v1/tickets", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Swagger_documents_login_and_bearer_authentication()
    {
        using var client = api.Client();
        var spec = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");
        var paths = spec.GetProperty("paths");
        Assert.Equal(35, paths.EnumerateObject().Sum(path =>
            path.Value.EnumerateObject().Count(p => p.Name is "get" or "post" or "patch")));
        var tickets = paths.GetProperty("/api/v1/tickets");
        Assert.True(tickets.TryGetProperty("get", out _));
        Assert.True(tickets.TryGetProperty("post", out _));
        foreach (var path in new[] { "/api/v1/tickets", "/api/v1/tickets/{protocol}/comments" })
        {
            var types = paths.GetProperty(path).GetProperty("post").GetProperty("requestBody").GetProperty("content");
            Assert.True(types.TryGetProperty("application/json", out _));
            var files = types.GetProperty("multipart/form-data").GetProperty("schema")
                .GetProperty("properties").GetProperty("files");
            Assert.Equal("binary", files.GetProperty("items").GetProperty("format").GetString());
            Assert.Equal(3, files.GetProperty("maxItems").GetInt32());
        }
        var login = paths.GetProperty("/api/v1/auth/login").GetProperty("post");
        Assert.Empty(login.GetProperty("security").EnumerateArray());
        Assert.True(spec.GetProperty("components").GetProperty("securitySchemes").TryGetProperty("Bearer", out _));
    }

    [Fact]
    public async Task Swagger_matches_required_fields_queue_filters_and_encoded_ticket_versions()
    {
        using var client = api.Client();
        var spec = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");
        var schemas = spec.GetProperty("components").GetProperty("schemas");
        var paths = spec.GetProperty("paths");
        var filters = paths.GetProperty("/api/v1/tickets").GetProperty("get").GetProperty("parameters");
        Assert.Equal(new[] { "assigneeId", "categoryId", "page", "pageSize", "priority", "requesterId", "search", "status" },
            filters.EnumerateArray().Select(p => p.GetProperty("name").GetString()).Order(StringComparer.Ordinal));

        void Required(string model, params string[] names) =>
            Assert.Equal(names.Order(StringComparer.Ordinal), schemas.GetProperty(model).GetProperty("required")
                .EnumerateArray().Select(p => p.GetString()).Order(StringComparer.Ordinal));

        Required("LoginRequest", "email", "password");
        Required("OpenTicketRequest", "title", "description", "categoryId");
        Required("CommentRequest", "content");
        Required("CreateUserRequest", "fullName", "email", "password", "role");
        Required("CreateCategoryRequest", "name");
        Assert.Equal(4000, schemas.GetProperty("CommentRequest").GetProperty("properties")
            .GetProperty("content").GetProperty("maxLength").GetInt32());
        foreach (var model in new[] { "EditUserRequest", "EditCategoryRequest" })
            Assert.Equal(1, schemas.GetProperty(model).GetProperty("minProperties").GetInt32());

        using var ana = await api.Login();
        var opened = await OpeningTests.Open(ana, await OpeningTests.ActiveCategory(ana));
        var encoded = opened.GetProperty("rowVersion").GetString()!;
        Assert.Equal(8, Convert.FromBase64String(encoded).Length);
        var actions = paths.EnumerateObject().Where(p => p.Name.StartsWith("/api/v1/tickets/{protocol}/"))
            .SelectMany(p => p.Value.EnumerateObject())
            .Where(o => o.Name is "post" or "patch")
            .Select(o => o.Value.GetProperty("requestBody").GetProperty("content")
                .GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString()!.Split('/')[^1])
            .Where(model => model != "CommentRequest").ToArray();
        Assert.Equal(11, actions.Length);
        foreach (var model in actions)
        {
            var field = schemas.GetProperty(model).GetProperty("properties").GetProperty("rowVersion");
            Assert.Equal(encoded.Length, field.GetProperty("minLength").GetInt32());
            Assert.Equal(encoded.Length, field.GetProperty("maxLength").GetInt32());
        }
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
        using var response = await client.GetAsync("/api/v1/categories");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var categories = await response.Content.ReadFromJsonAsync<JsonElement[]>();
        Assert.Equal(5, categories!.Length);
        Assert.DoesNotContain(categories, c => c.GetProperty("name").GetString() == "Demonstração inativa");
    }

    [Fact]
    public async Task Missing_token_uses_invalid_token_problem()
    {
        using var client = api.Client();
        var missing = await client.GetAsync("/api/v1/auth/me");
        await ProblemAssert.ReadAsync(missing, HttpStatusCode.Unauthorized, "INVALID_TOKEN");
    }

    [Theory]
    [InlineData("ana@example.com")]
    [InlineData("absent@example.com")]
    public async Task Failed_login_does_not_reveal_whether_the_account_exists(string email)
    {
        using var client = api.Client();
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "wrong" });
        await AssertInvalidCredentials(response);
    }

    private static async Task AssertInvalidCredentials(HttpResponseMessage response)
    {
        var problem = await ProblemAssert.ReadAsync(response, HttpStatusCode.Unauthorized, "INVALID_CREDENTIALS");
        Assert.Equal("E-mail ou senha inválidos.", problem.GetProperty("title").GetString());
        Assert.False(problem.TryGetProperty("accessToken", out _));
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
                using var anonymous = api.Client();
                var login = await anonymous.PostAsJsonAsync("/api/v1/auth/login",
                    new { email = user.Email, password = api.Password });
                await AssertInvalidCredentials(login);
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
