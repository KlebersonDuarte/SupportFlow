using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SupportFlow.Core;

namespace SupportFlow.IntegrationTests;

[Collection("api")]
public class QueueTests(ApiFixture api)
{
    private const string Path = "/api/v1/tickets";

    [Fact]
    public async Task Visibility_applies_before_filters_counts_and_paging()
    {
        using var owner = await api.Login();
        using var other = await api.Login("bruno");
        using var staff = await api.Login("marina");
        var category = await OpeningTests.ActiveCategory(owner);
        var created = await OpeningTests.Open(owner, category);
        var requester = created.GetProperty("requester").GetProperty("id").GetInt64();
        var protocol = created.GetProperty("protocol").GetString();
        var query = $"{Path}?requesterId={requester}&categoryId={category}&status=Open&priority=Normal&search={protocol}";

        foreach (var client in new[] { owner, staff })
        {
            var visible = await client.GetFromJsonAsync<JsonElement>(query);
            Assert.Equal(1, visible.GetProperty("totalCount").GetInt32());
            var item = Assert.Single(visible.GetProperty("items").EnumerateArray());
            Assert.Equal(protocol, item.GetProperty("protocol").GetString());
            Assert.Equal(created.GetProperty("rowVersion").GetString(), item.GetProperty("rowVersion").GetString());
            Assert.False(item.TryGetProperty("description", out _));
        }
        var hidden = await other.GetFromJsonAsync<JsonElement>(query);
        Assert.Equal(0, hidden.GetProperty("totalCount").GetInt32());
        Assert.Empty(hidden.GetProperty("items").EnumerateArray());
        var beyond = await owner.GetFromJsonAsync<JsonElement>(query + "&page=2147483647&pageSize=100");
        Assert.Empty(beyond.GetProperty("items").EnumerateArray());
        Assert.Equal(1, beyond.GetProperty("totalPages").GetInt32());
    }

    [Fact]
    public async Task Queue_orders_by_priority_age_then_protocol_and_hides_finished_work_by_default()
    {
        using var owner = await api.Login();
        using var staff = await api.Login("carlos");
        var tag = Guid.NewGuid().ToString("N");
        var categoryId = await OpeningTests.ActiveCategory(owner);
        var numbers = new List<long>();
        for (var index = 0; index < 5; index++)
        {
            var response = await owner.PostAsJsonAsync(Path, new { title = $"Rede {tag}", description = "Teste", categoryId });
            response.EnsureSuccessStatusCode();
            var created = await response.Content.ReadFromJsonAsync<JsonElement>();
            numbers.Add(long.Parse(created.GetProperty("protocol").GetString()![3..]));
        }

        await api.WithDb(async db =>
        {
            var now = DateTime.UtcNow;
            await db.Tickets.Where(t => numbers.Contains(t.Protocol))
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.CreatedAt, now));
            await db.Tickets.Where(t => t.Protocol == numbers[2])
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.CreatedAt, now.AddMinutes(-1)));
            await db.Tickets.Where(t => t.Protocol == numbers[3])
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Priority, Priority.High));
            await db.Tickets.Where(t => t.Protocol == numbers[4])
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TicketStatus.Cancelled));
        });

        var query = $"{Path}?search={tag}";
        var page = await staff.GetFromJsonAsync<JsonElement>(query);
        Assert.Equal(4, page.GetProperty("totalCount").GetInt32());
        var actual = page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("protocol").GetString());
        Assert.Equal(new[] { 3, 2, 0, 1 }.Select(i => TicketProtocol.Format(numbers[i])), actual);
        var second = await staff.GetFromJsonAsync<JsonElement>(query + "&pageSize=2&page=2");
        Assert.Equal(2, second.GetProperty("totalPages").GetInt32());
        Assert.Equal(TicketProtocol.Format(numbers[0]), second.GetProperty("items")[0].GetProperty("protocol").GetString());
        var closed = await staff.GetFromJsonAsync<JsonElement>(query + "&status=Cancelled");
        Assert.Equal(1, closed.GetProperty("totalCount").GetInt32());
        var all = await owner.GetFromJsonAsync<JsonElement>(query);
        Assert.Equal(5, all.GetProperty("totalCount").GetInt32());
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=101")]
    [InlineData("status=Unknown")]
    [InlineData("assigneeId=-1")]
    public async Task Invalid_filters_return_validation_problem(string query)
    {
        using var reader = await api.Login();
        var result = await reader.GetAsync(Path + "?" + query);
        await ProblemAssert.ReadAsync(result, HttpStatusCode.BadRequest, "VALIDATION_ERROR");
    }
}
