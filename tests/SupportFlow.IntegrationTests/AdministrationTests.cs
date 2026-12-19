using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SupportFlow.Core;

namespace SupportFlow.IntegrationTests;

public sealed class AdministrationFixture : ApiFixture
{
    protected override string DatabaseName => "SupportFlowAdminTests";
}

[CollectionDefinition("administration", DisableParallelization = true)]
public sealed class AdministrationCollection : ICollectionFixture<AdministrationFixture>;

[Collection("administration")]
public sealed partial class AdministrationTests(AdministrationFixture api)
{
    private const string Users = "/api/v1/admin/users";
    private const string Categories = "/api/v1/admin/categories";
    private const string Me = "/api/v1/auth/me";
    private const string Logout = "/api/v1/auth/logout";
    private const string Tickets = "/api/v1/tickets";

    private object Account(string name, string role) =>
        new { fullName = "Teste " + name, email = name + "@example.com", password = api.Password, role };

    private static async Task<JsonElement> Body(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        Assert.Equal(status, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<long> CreateUser(HttpClient admin, string name, string role)
    {
        var response = await admin.PostAsJsonAsync(Users, Account(name, role));
        var user = await Body(response, HttpStatusCode.Created);
        PublicData(user);
        Assert.True(user.GetProperty("isActive").GetBoolean());
        Assert.Equal(role, user.GetProperty("role").GetString());
        var id = user.GetProperty("id").GetInt64();
        Assert.Equal($"{Users}/{id}", response.Headers.Location?.OriginalString);
        return id;
    }

    private static void PublicData(JsonElement user) =>
        Assert.Equal(new[] { "createdAt", "email", "fullName", "id", "isActive", "role" },
            user.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));

    private static async Task<long> Id(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>(Me)).GetProperty("id").GetInt64();

    [Fact]
    public async Task Created_user_location_resolves_on_the_callers_origin()
    {
        using var admin = await api.Login("marina");
        using var response = await admin.PostAsJsonAsync(Users, Account("location", "Requester"));
        var created = await Body(response, HttpStatusCode.Created);
        var location = response.Headers.Location;
        Assert.NotNull(location);
        Assert.False(location.IsAbsoluteUri);
        var saved = await admin.GetFromJsonAsync<JsonElement>(location);
        Assert.Equal(created.GetProperty("id").GetInt64(), saved.GetProperty("id").GetInt64());
    }

    [Fact]
    public async Task All_administration_routes_require_admin_and_logout_requires_login()
    {
        using var anonymous = api.Client();
        using var requester = await api.Login();
        using var tech = await api.Login("carlos");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync(Logout, null)).StatusCode);
        foreach (var (client, expected) in new[] { (anonymous, HttpStatusCode.Unauthorized),
                     (requester, HttpStatusCode.Forbidden), (tech, HttpStatusCode.Forbidden) })
        {
            Assert.Equal(expected, (await client.GetAsync(Users + "/1")).StatusCode);
            foreach (var path in new[] { Users, Categories })
            {
                Assert.Equal(expected, (await client.GetAsync(path)).StatusCode);
                Assert.Equal(expected, (await client.PostAsJsonAsync(path, new { })).StatusCode);
                Assert.Equal(expected, (await client.PatchAsJsonAsync(path + "/1", new { })).StatusCode);
                Assert.Equal(expected, (await client.PostAsync(path + "/1/activate", null)).StatusCode);
                Assert.Equal(expected, (await client.PostAsync(path + "/1/deactivate", null)).StatusCode);
            }
        }
    }

    [Theory]
    [InlineData(Users)]
    [InlineData(Categories)]
    public async Task Admin_lists_are_paged_and_unknown_ids_return_not_found(string path)
    {
        using var admin = await api.Login("marina");
        var first = await admin.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(1, first.GetProperty("page").GetInt32());
        Assert.Equal(20, first.GetProperty("pageSize").GetInt32());
        var page = await admin.GetFromJsonAsync<JsonElement>(path + "?page=2&pageSize=2");
        Assert.Equal(first.GetProperty("items")[2].GetRawText(), page.GetProperty("items")[0].GetRawText());
        Assert.Equal((first.GetProperty("totalCount").GetInt32() + 1) / 2, page.GetProperty("totalPages").GetInt32());
        var empty = await admin.GetFromJsonAsync<JsonElement>(path + "?page=2147483647&pageSize=100");
        Assert.Empty(empty.GetProperty("items").EnumerateArray());
        foreach (var query in new[] { "?page=0", "?pageSize=101", "?pageSize=0" })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync(path + query)).StatusCode);

        var missing = path + "/999999";
        if (path == Users)
        {
            Assert.All(first.GetProperty("items").EnumerateArray(), PublicData);
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(missing)).StatusCode);
        }
        object edit = path == Users ? new { fullName = "Nome" } : new { name = "Nome" };
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PatchAsJsonAsync(missing, edit)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync(missing + "/activate", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync(missing + "/deactivate", null)).StatusCode);
    }

    [Fact]
    public async Task Invalid_fields_and_attempts_to_change_credentials_or_role_are_rejected()
    {
        using var admin = await api.Login("marina");
        var path = $"{Users}/{await Id(admin)}";
        foreach (var edit in new object[] { new { }, new { email = "invalido" }, new { fullName = " " },
                     new { fullName = new string('a', 151) }, new { email = (string?)null },
                     new { fullName = "Outro", role = "Requester" }, new { password = "nova" }, new { isActive = false } })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync(path, edit)).StatusCode);
        foreach (var create in new object[] { Account("invalid", "Supervisor"),
                     new { fullName = "A", email = "test@example.com", password = api.Password },
                     new { fullName = "A", email = "test@example.com", password = " ", role = "Admin" },
                     Account(new string('a', 245), "Requester") })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(Users, create)).StatusCode);
        foreach (var edit in new object[] { new { }, new { name = (string?)null }, new { name = " " },
                     new { name = new string('x', 101) }, new { description = new string('y', 301) }, new { isActive = false } })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync(Categories + "/1", edit)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(Categories, new { name = " " })).StatusCode);
    }

    [Theory]
    [InlineData(Users, "DUPLICATE_EMAIL")]
    [InlineData(Categories, "DUPLICATE_CATEGORY")]
    public async Task Concurrent_creates_and_edits_respect_unique_keys(string path, string code)
    {
        using var admin = await api.Login("marina");
        object create = path == Users ? Account("unique", "Requester") : new { name = "Duplicada" };
        var pair = await Task.WhenAll(admin.PostAsJsonAsync(path, create), admin.PostAsJsonAsync(path, create));
        var created = await Body(Assert.Single(pair, r => r.IsSuccessStatusCode), HttpStatusCode.Created);
        await ProblemAssert.ReadAsync(Assert.Single(pair, r => !r.IsSuccessStatusCode), HttpStatusCode.Conflict, code);
        object edit = path == Users ? new { email = "marina@example.com" } : new { name = "Rede" };
        var response = await admin.PatchAsJsonAsync(path + "/" + created.GetProperty("id"), edit);
        await ProblemAssert.ReadAsync(response, HttpStatusCode.Conflict, code);
    }

    [Fact]
    public async Task Changing_seed_email_revokes_both_sessions_and_restart_does_not_recreate_account()
    {
        using var admin = await api.Login("marina");
        using var first = await api.Login("bruno");
        using var second = await api.Login("bruno");
        var id = await Id(first);
        var path = $"{Users}/{id}";
        var named = await Body(await admin.PatchAsJsonAsync(path, new { fullName = " Bruno Lima " }));
        PublicData(named);
        Assert.Equal("Bruno Lima", named.GetProperty("fullName").GetString());
        Assert.Equal(id, await Id(first));
        var changed = await Body(await admin.PatchAsJsonAsync(path, new { email = "renamed@example.com" }));
        PublicData(changed);
        Assert.Equal(HttpStatusCode.Unauthorized, (await first.GetAsync(Me)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync(Me)).StatusCode);
        using var restarted = api.WithWebHostBuilder(_ => { });
        using var client = restarted.CreateClient();
        var old = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "bruno@example.com", password = api.Password });
        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        using var renamed = await api.Login("renamed");
        Assert.Equal(id, await Id(renamed));
        await api.WithDb(async db => Assert.False(await db.Users.AnyAsync(u => u.Email == "bruno@example.com")));
    }

    [Theory]
    [InlineData("ana")]
    [InlineData("lia")]
    [InlineData("marina")]
    public async Task Logout_revokes_all_sessions_of_only_one_user(string name)
    {
        using var first = await api.Login(name);
        using var second = await api.Login(name);
        using var other = await api.Login("carlos");
        var id = await Id(first);
        Assert.Equal(HttpStatusCode.NoContent, (await first.PostAsync(Logout, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await first.GetAsync(Me)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync(Me)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync(Me)).StatusCode);
        using var fresh = await api.Login(name);
        Assert.Equal(id, await Id(fresh));
    }

    [Fact]
    public async Task Two_admins_cannot_deactivate_the_last_active_admin_concurrently()
    {
        using var marina = await api.Login("marina");
        var marinaId = await Id(marina);
        var newId = await CreateUser(marina, "second", "Admin");
        using var other = await api.Login("second");
        var responses = await Task.WhenAll(marina.PostAsync($"{Users}/{marinaId}/deactivate", null),
            other.PostAsync($"{Users}/{newId}/deactivate", null));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.NoContent);
        await ProblemAssert.ReadAsync(Assert.Single(responses, r => !r.IsSuccessStatusCode),
            HttpStatusCode.Conflict, "LAST_ACTIVE_ADMIN");
        await api.WithDb(async db => Assert.Equal(1, await db.Users.CountAsync(u => u.Role == Role.Admin && u.IsActive)));
        if (responses[0].IsSuccessStatusCode)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await other.PostAsync($"{Users}/{marinaId}/activate", null)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await other.PostAsync($"{Users}/{newId}/deactivate", null)).StatusCode);
        }
    }
}
