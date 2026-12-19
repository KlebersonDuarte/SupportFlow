using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SupportFlow.Core;

namespace SupportFlow.IntegrationTests;

[Collection("api")]
public class OpeningTests(ApiFixture api)
{
    private const string Path = "/api/v1/tickets";

    internal static async Task<int> ActiveCategory(HttpClient client)
    {
        var categories = await client.GetFromJsonAsync<JsonElement[]>("/api/v1/categories");
        return categories!.First().GetProperty("id").GetInt32();
    }

    internal static async Task<JsonElement> Open(HttpClient client, int categoryId)
    {
        var response = await client.PostAsJsonAsync(Path, new
        {
            title = "Rede indisponível", description = "Sem conexão", categoryId
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var data = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(Path + "/" + data.GetProperty("protocol").GetString(), response.Headers.Location?.OriginalString);
        return data;
    }

    [Fact]
    public async Task Parallel_openings_each_commit_one_event_and_a_distinct_protocol()
    {
        using var client = await api.Login();
        int category = await ActiveCategory(client);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Open(client, category)));
        var numbers = results.Select(r => long.Parse(r.GetProperty("protocol").GetString()![3..])).ToArray();
        Assert.Equal(8, numbers.Distinct().Count());
        await api.WithDb(async db =>
        {
            var saved = await db.Tickets.Include(t => t.History).Where(t => numbers.Contains(t.Protocol)).ToListAsync();
            Assert.Equal(8, saved.Count);
            foreach (var ticket in saved)
            {
                var item = Assert.Single(ticket.History);
                Assert.Equal(ticket.RequesterId, item.ActorId);
                Assert.Equal(TicketAction.Created, item.Action);
                Assert.Equal(1, item.SequenceNumber);
            }
        });
    }

    [Fact]
    public async Task Failed_history_write_rolls_back_ticket_in_the_test_database()
    {
        using var client = await api.Login();
        int category = await ActiveCategory(client);
        await api.WithDb(async db =>
        {
            var before = await db.Tickets.CountAsync();
            var events = await db.TicketHistory.CountAsync();
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE TicketHistory WITH NOCHECK ADD CONSTRAINT TestRejectOpening CHECK (SequenceNumber <> 1)");
            try
            {
                var response = await client.PostAsJsonAsync(Path, new { title = "Teste", description = "Falha", categoryId = category });
                Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
                Assert.Equal(before, await db.Tickets.CountAsync());
                Assert.Equal(events, await db.TicketHistory.CountAsync());
            }
            finally
            {
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE TicketHistory DROP CONSTRAINT TestRejectOpening");
            }
        });
    }

    [Theory]
    [InlineData("carlos")]
    [InlineData("marina")]
    public async Task Staff_cannot_open_tickets(string name)
    {
        using var client = await api.Login(name);
        var response = await client.PostAsJsonAsync(Path, new { title = "Rede", description = "Falha", categoryId = 1 });
        await ProblemAssert.ReadAsync(response, HttpStatusCode.Forbidden, "FORBIDDEN");
    }

    [Fact]
    public async Task Invalid_fields_and_unavailable_categories_do_not_persist_tickets()
    {
        using var client = await api.Login();
        await api.WithDb(async db =>
        {
            var count = await db.Tickets.CountAsync();
            var inactive = await db.Categories.SingleAsync(c => !c.IsActive);
            foreach (var categoryId in new[] { inactive.Id, int.MaxValue })
            {
                var result = await client.PostAsJsonAsync(Path, new { title = "Rede", description = "Falha", categoryId });
                await ProblemAssert.ReadAsync(result, HttpStatusCode.UnprocessableEntity, "INVALID_CATEGORY");
            }
            foreach (var (title, description) in new[] { (" ", "Rede"), ("a", " "), (new string('a', 151), "b"), ("a", new string('b', 4001)) })
            {
                var result = await client.PostAsJsonAsync(Path, new { title, description, categoryId = 1 });
                var problem = await ProblemAssert.ReadAsync(result, HttpStatusCode.BadRequest, "VALIDATION_ERROR");
                var field = string.IsNullOrWhiteSpace(title) || title.Length > 150 ? "title" : "description";
                Assert.NotEmpty(problem.GetProperty("errors").GetProperty(field).EnumerateArray());
            }
            Assert.Equal(count, await db.Tickets.CountAsync());
        });
    }
}
