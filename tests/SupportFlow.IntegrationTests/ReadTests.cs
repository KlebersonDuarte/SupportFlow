using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SupportFlow.Core;

namespace SupportFlow.IntegrationTests;

[Collection("api")]
public class ReadTests(ApiFixture api)
{
    private const string Path = "/api/v1/tickets/";

    private static async Task<string> CreateTicket(HttpClient client)
    {
        var result = await OpeningTests.Open(client, await OpeningTests.ActiveCategory(client));
        return Path + result.GetProperty("protocol").GetString();
    }

    [Fact]
    public async Task Requester_cannot_override_ownership_or_initial_state()
    {
        using var client = await api.Login();
        var me = await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/me");
        var response = await client.PostAsJsonAsync(Path, new
        {
            title = "Rede", description = "Teste", categoryId = await OpeningTests.ActiveCategory(client),
            requesterId = -1, assigneeId = 7, priority = "High", status = "Closed"
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var ticket = await client.GetFromJsonAsync<JsonElement>(response.Headers.Location);
        Assert.Equal(me.GetProperty("id").GetInt64(), ticket.GetProperty("requester").GetProperty("id").GetInt64());
        Assert.Equal("Open", ticket.GetProperty("status").GetString());
        Assert.Equal("Normal", ticket.GetProperty("priority").GetString());
        Assert.Equal(JsonValueKind.Null, ticket.GetProperty("assignee").ValueKind);
        Assert.Equal(8, ticket.GetProperty("rowVersion").GetBytesFromBase64().Length);
        Assert.EndsWith("Z", ticket.GetProperty("createdAt").GetString());
        Assert.DoesNotContain("passwordHash", ticket.ToString());
    }

    [Fact]
    public async Task Another_requester_cannot_distinguish_hidden_from_absent()
    {
        using var owner = await api.Login();
        using var other = await api.Login("bruno");
        var path = await CreateTicket(owner);
        foreach (var resource in new[] { path, Path + "SF-999999", Path + "SF-42" })
        {
            foreach (var suffix in new[] { "", "/history" })
            {
                var response = await other.GetAsync(resource + suffix);
                await ProblemAssert.ReadAsync(response, HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
            }
        }
    }

    [Theory]
    [InlineData("ana")]
    [InlineData("carlos")]
    [InlineData("marina")]
    public async Task Owner_and_staff_can_read_detail_and_created_event(string name)
    {
        using var owner = await api.Login();
        var path = await CreateTicket(owner);
        using var reader = await api.Login(name);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(path)).StatusCode);
        var history = await reader.GetFromJsonAsync<JsonElement>(path + "/history");
        Assert.Equal(1, history.GetProperty("page").GetInt32());
        Assert.Equal(20, history.GetProperty("pageSize").GetInt32());
        var item = Assert.Single(history.GetProperty("items").EnumerateArray());
        Assert.Equal("Created", item.GetProperty("action").GetString());
        Assert.Equal("Ana Lima", item.GetProperty("actor").GetProperty("fullName").GetString());
        Assert.Equal("Open", item.GetProperty("toStatus").GetString());
        Assert.Equal(1, item.GetProperty("sequenceNumber").GetInt32());
    }

    [Fact]
    public async Task Opening_event_keeps_original_category_name_after_rename()
    {
        using var client = await api.Login();
        var categoryId = await OpeningTests.ActiveCategory(client);
        var ticket = await OpeningTests.Open(client, categoryId);
        var original = ticket.GetProperty("category").GetProperty("name").GetString();
        var path = Path + ticket.GetProperty("protocol").GetString();

        await api.WithDb(async db =>
        {
            var category = db.Categories.Where(c => c.Id == categoryId);
            const string newName = "Categoria renomeada";
            await category.ExecuteUpdateAsync(set => set.SetProperty(c => c.Name, newName));
            try
            {
                var detail = await client.GetFromJsonAsync<JsonElement>(path);
                Assert.Equal(newName, detail.GetProperty("category").GetProperty("name").GetString());
                var history = await client.GetFromJsonAsync<JsonElement>(path + "/history");
                var snapshot = history.GetProperty("items")[0].GetProperty("toCategory");
                Assert.Equal(categoryId, snapshot.GetProperty("id").GetInt32());
                Assert.Equal(original, snapshot.GetProperty("name").GetString());
            }
            finally
            {
                await category.ExecuteUpdateAsync(set => set.SetProperty(c => c.Name, original!));
            }
        });
    }

    [Fact]
    public async Task History_pages_are_ordered_and_large_offsets_return_empty_pages()
    {
        using var client = await api.Login();
        var path = await CreateTicket(client);
        var protocol = long.Parse(path.Split('-').Last());
        await api.WithDb(async db =>
        {
            var ticket = await db.Tickets.SingleAsync(t => t.Protocol == protocol);
            // Synthetic events exercise pagination without implementing later workflow actions.
            foreach (int sequence in new[] { 3, 2 })
                db.TicketHistory.Add(new TicketEvent
                {
                    TicketId = ticket.Id, ActorId = ticket.RequesterId, Action = TicketAction.Created,
                    SequenceNumber = sequence, CreatedAt = DateTime.UtcNow
                });
            await db.SaveChangesAsync();
        });
        var history = path + "/history";
        var page = await client.GetFromJsonAsync<JsonElement>(history + "?page=2&pageSize=1");
        Assert.Equal(3, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(3, page.GetProperty("totalPages").GetInt32());
        Assert.Equal(2, page.GetProperty("items")[0].GetProperty("sequenceNumber").GetInt32());
        var beyond = await client.GetFromJsonAsync<JsonElement>(history + "?page=2147483647&pageSize=100");
        Assert.Empty(beyond.GetProperty("items").EnumerateArray());
        foreach (var query in new[] { "?page=0", "?pageSize=0", "?pageSize=101", "?page=abc" })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(history + query)).StatusCode);
    }
}
