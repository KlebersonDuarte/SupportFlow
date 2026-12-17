using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SupportFlow.Core;

namespace SupportFlow.IntegrationTests;

public sealed partial class AdministrationTests
{
    private static string PathOf(JsonElement ticket) => Tickets + "/" + ticket.GetProperty("protocol").GetString();
    private static string Version(JsonElement ticket) => ticket.GetProperty("rowVersion").GetString()!;

    [Fact]
    public async Task Technician_must_transfer_work_before_deactivation_and_old_tokens_stay_invalid()
    {
        using var admin = await api.Login("marina");
        using var ana = await api.Login();
        using var lia = await api.Login("lia");
        var id = await CreateUser(admin, "busy", "Technician");
        using var tech = await api.Login("busy");
        var userPath = $"{Users}/{id}";
        var ticket = await OpeningTests.Open(ana, await OpeningTests.ActiveCategory(ana));
        var path = PathOf(ticket);
        var assigned = await Body(await admin.PostAsJsonAsync(path + "/assign",
            new { assigneeId = id, rowVersion = Version(ticket) }));
        await ProblemAssert.ReadAsync(await admin.PostAsync(userPath + "/deactivate", null),
            HttpStatusCode.Conflict, "TECHNICIAN_BUSY");
        Assert.Equal(id, await Id(tech));
        await Body(await admin.PostAsJsonAsync(path + "/transfer",
            new { assigneeId = await Id(lia), reason = "Novo turno", rowVersion = Version(assigned) }));

        foreach (var action in new[] { "deactivate", "activate" })
        {
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync(userPath + "/" + action, null)).StatusCode);
            await api.WithDb(async db =>
            {
                var before = await db.Users.AsNoTracking().SingleAsync(u => u.Id == id);
                Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync(userPath + "/" + action, null)).StatusCode);
                var after = await db.Users.AsNoTracking().SingleAsync(u => u.Id == id);
                Assert.Equal(before.RowVersion, after.RowVersion);
                Assert.Equal(before.SecurityVersion, after.SecurityVersion);
            });
            var detail = await admin.GetFromJsonAsync<JsonElement>(userPath);
            PublicData(detail);
            Assert.Equal(action == "activate", detail.GetProperty("isActive").GetBoolean());
            Assert.Equal(HttpStatusCode.Unauthorized, (await tech.GetAsync(Me)).StatusCode);
        }
        using var fresh = await api.Login("busy");
        Assert.Equal(id, await Id(fresh));
    }

    [Fact]
    public async Task Assignment_competing_with_deactivation_never_leaves_an_inactive_assignee()
    {
        using var admin = await api.Login("marina");
        using var ana = await api.Login();
        var id = await CreateUser(admin, "race", "Technician");
        var ticket = await OpeningTests.Open(ana, await OpeningTests.ActiveCategory(ana));
        var pair = await Task.WhenAll(
            admin.PostAsJsonAsync(PathOf(ticket) + "/assign", new { assigneeId = id, rowVersion = Version(ticket) }),
            admin.PostAsync($"{Users}/{id}/deactivate", null));
        if (pair[0].StatusCode == HttpStatusCode.OK)
            await ProblemAssert.ReadAsync(pair[1], HttpStatusCode.Conflict, "TECHNICIAN_BUSY");
        else
        {
            Assert.Equal(HttpStatusCode.NoContent, pair[1].StatusCode);
            await ProblemAssert.ReadAsync(pair[0], HttpStatusCode.UnprocessableEntity, "INVALID_ASSIGNEE");
        }
        await api.WithDb(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.Id == id);
            Assert.Equal(user.IsActive,
                await db.Tickets.AnyAsync(t => t.AssigneeId == id && t.Status == TicketStatus.InProgress));
        });
    }

    [Fact]
    public async Task Deactivating_requester_preserves_ticket_and_enables_administrative_closure()
    {
        using var admin = await api.Login("marina");
        using var tech = await api.Login("carlos");
        var id = await CreateUser(admin, "owner", "Requester");
        using var owner = await api.Login("owner");
        var ticket = await OpeningTests.Open(owner, await OpeningTests.ActiveCategory(owner));
        var path = PathOf(ticket);
        var claimed = await Body(await tech.PostAsJsonAsync(path + "/claim", new { rowVersion = Version(ticket) }));
        var solved = await Body(await tech.PostAsJsonAsync(path + "/resolve",
            new { resolution = "Conexão restaurada", rowVersion = Version(claimed) }));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{Users}/{id}/deactivate", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await owner.GetAsync(path)).StatusCode);
        var users = await admin.GetFromJsonAsync<JsonElement>(Users);
        Assert.Contains(users.GetProperty("items").EnumerateArray(),
            u => u.GetProperty("id").GetInt64() == id && !u.GetProperty("isActive").GetBoolean());
        var closed = await Body(await admin.PostAsJsonAsync(path + "/administrative-close",
            new { reason = "Solicitante inativo", rowVersion = Version(solved) }));
        Assert.Equal(path, PathOf(closed));
        Assert.Equal("Closed", closed.GetProperty("status").GetString());
        var detail = await admin.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(id, detail.GetProperty("requester").GetProperty("id").GetInt64());
        Assert.Equal("Closed", detail.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Category_rename_preserves_history_and_inactive_category_blocks_new_selections()
    {
        using var admin = await api.Login("marina");
        using var ana = await api.Login();
        using var tech = await api.Login("carlos");
        var original = await OpeningTests.ActiveCategory(ana);
        var created = await Body(await admin.PostAsJsonAsync(Categories,
            new { name = " Impressão ", description = "Multifuncionais" }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetInt32();
        var path = $"{Categories}/{id}";
        var ticket = await OpeningTests.Open(ana, id);
        var edited = await Body(await admin.PatchAsJsonAsync(path, new { name = "Impressoras" }));
        Assert.Equal("Multifuncionais", edited.GetProperty("description").GetString());
        var cleared = await Body(await admin.PatchAsJsonAsync(path, new { description = (string?)null }));
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("description").ValueKind);
        Assert.Equal("Impressoras", cleared.GetProperty("name").GetString());
        await SetCategoryTwice(admin, path, id, "deactivate");

        var current = await admin.GetFromJsonAsync<JsonElement>(PathOf(ticket));
        Assert.Equal("Impressoras", current.GetProperty("category").GetProperty("name").GetString());
        var history = await admin.GetFromJsonAsync<JsonElement>(PathOf(ticket) + "/history");
        Assert.Equal("Impressão", history.GetProperty("items")[0].GetProperty("toCategory").GetProperty("name").GetString());
        var catalog = await admin.GetFromJsonAsync<JsonElement>(Categories);
        Assert.Contains(catalog.GetProperty("items").EnumerateArray(),
            c => c.GetProperty("id").GetInt32() == id && !c.GetProperty("isActive").GetBoolean());
        Assert.DoesNotContain((await ana.GetFromJsonAsync<JsonElement[]>("/api/v1/categories"))!,
            c => c.GetProperty("id").GetInt32() == id);
        await ProblemAssert.ReadAsync(await ana.PostAsJsonAsync(Tickets,
            new { title = "Rede", description = "Falha", categoryId = id }), HttpStatusCode.UnprocessableEntity, "INVALID_CATEGORY");
        var second = await OpeningTests.Open(ana, original);
        var claimed = await Body(await tech.PostAsJsonAsync(PathOf(second) + "/claim", new { rowVersion = Version(second) }));
        await ProblemAssert.ReadAsync(await tech.PatchAsJsonAsync(PathOf(second) + "/category",
            new { categoryId = id, rowVersion = Version(claimed) }), HttpStatusCode.UnprocessableEntity, "INVALID_CATEGORY");
        await SetCategoryTwice(admin, path, id, "activate");
        Assert.Contains((await ana.GetFromJsonAsync<JsonElement[]>("/api/v1/categories"))!,
            c => c.GetProperty("id").GetInt32() == id);
    }

    private async Task SetCategoryTwice(HttpClient admin, string path, int id, string action)
    {
        var endpoint = path + "/" + action;
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync(endpoint, null)).StatusCode);
        await api.WithDb(async db =>
        {
            var before = await db.Categories.AsNoTracking().SingleAsync(c => c.Id == id);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync(endpoint, null)).StatusCode);
            var after = await db.Categories.AsNoTracking().SingleAsync(c => c.Id == id);
            Assert.Equal(before.UpdatedAt, after.UpdatedAt);
            Assert.Equal(action == "activate", after.IsActive);
        });
    }
}
