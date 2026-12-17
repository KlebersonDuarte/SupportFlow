using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace SupportFlow.IntegrationTests;

[Collection("api")]
public class TicketLifecycleTests(ApiFixture api)
{
    private static async Task<JsonElement> Open(HttpClient requester) =>
        await OpeningTests.Open(requester, await OpeningTests.ActiveCategory(requester));

    private static string PathOf(JsonElement ticket) => "/api/v1/tickets/" + ticket.GetProperty("protocol").GetString();
    private static string Version(JsonElement ticket) => ticket.GetProperty("rowVersion").GetString()!;
    private static async Task<long> Id(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetInt64();

    internal static async Task<JsonElement> Change(HttpClient client, JsonElement ticket, string action,
        string expectedStatus, string? reason = null, string? resolution = null, long? assigneeId = null)
    {
        var body = new Dictionary<string, object> { ["rowVersion"] = Version(ticket) };
        if (reason != null) body["reason"] = reason;
        if (resolution != null) body["resolution"] = resolution;
        if (assigneeId != null) body["assigneeId"] = assigneeId;
        using var response = await client.PostAsJsonAsync(PathOf(ticket) + "/" + action, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(PathOf(ticket), PathOf(result));
        Assert.NotEqual(Version(ticket), Version(result));
        Assert.Equal(expectedStatus, result.GetProperty("status").GetString());
        if (expectedStatus != "InProgress")
            Assert.Equal(JsonValueKind.Null, result.GetProperty("assignee").ValueKind);
        return result;
    }

    private async Task WhileInactive(string account, Func<Task> verify) =>
        await api.WithDb(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.Email == account + "@example.com");
            user.IsActive = false;
            await db.SaveChangesAsync();
            try { await verify(); }
            finally
            {
                user.IsActive = true;
                user.SecurityVersion++;
                await db.SaveChangesAsync();
            }
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reopen_uses_only_the_last_solution_and_preserves_both_attempts(bool lastAuthorActive)
    {
        using var ana = await api.Login();
        using var carlos = await api.Login("carlos");
        using var lia = await api.Login("lia");
        using var admin = await api.Login("marina");
        var opened = await Open(ana);
        var path = PathOf(opened);
        var claimed = await Change(carlos, opened, "claim", "InProgress");
        var first = await Change(carlos, claimed, "resolve", "Resolved", resolution: " Cabo novo ");
        var resumed = await Change(ana, first, "reopen", "InProgress", "Ainda sem rede");
        Assert.Equal(await Id(carlos), resumed.GetProperty("assignee").GetProperty("id").GetInt64());
        var liaId = await Id(lia);
        var transferred = await Change(admin, resumed, "transfer", "InProgress", "Novo turno", assigneeId: liaId);
        var second = await Change(lia, transferred, "resolve", "Resolved", resolution: "Porta nova");

        var page = await admin.GetFromJsonAsync<JsonElement>(path + "/solutions?pageSize=1&page=2");
        Assert.Equal(2, page.GetProperty("totalPages").GetInt32());
        var item = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(6, item.GetProperty("sequenceNumber").GetInt32());
        Assert.Equal("Porta nova", item.GetProperty("resolution").GetString());
        Assert.Equal(liaId, item.GetProperty("author").GetProperty("id").GetInt64());
        if (lastAuthorActive)
        {
            var current = await Change(ana, second, "reopen", "InProgress", "Sem sinal");
            Assert.Equal(liaId, current.GetProperty("assignee").GetProperty("id").GetInt64());
        }
        else
        {
            await WhileInactive("lia", async () => await Change(ana, second, "reopen", "Open", "Sem sinal"));
        }

        var solutions = await ana.GetFromJsonAsync<JsonElement>(path + "/solutions");
        var items = solutions.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { 3, 6 }, items.Select(i => i.GetProperty("sequenceNumber").GetInt32()));
        Assert.Equal("Cabo novo", items[0].GetProperty("resolution").GetString());
        Assert.Equal(await Id(carlos), items[0].GetProperty("author").GetProperty("id").GetInt64());
        Assert.Equal(item.GetRawText(), items[1].GetRawText());
        var history = await ana.GetFromJsonAsync<JsonElement>(path + "/history");
        Assert.Equal(7, history.GetProperty("totalCount").GetInt32());
        Assert.Equal(history.GetProperty("items")[5].GetProperty("createdAt").GetDateTime(),
            items[1].GetProperty("createdAt").GetDateTime());
    }

    [Fact]
    public async Task Confirmation_closes_and_preserves_the_solution()
    {
        using var ana = await api.Login();
        using var carlos = await api.Login("carlos");
        var claimed = await Change(carlos, await Open(ana), "claim", "InProgress");
        var resolved = await Change(carlos, claimed, "resolve", "Resolved", resolution: new string('x', 4000));
        var path = PathOf(resolved);
        var waiting = await ana.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(JsonValueKind.Null, waiting.GetProperty("closedAt").ValueKind);
        var closed = await Change(ana, resolved, "confirm", "Closed");
        var detail = await ana.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(closed.GetProperty("updatedAt").GetDateTime(), detail.GetProperty("closedAt").GetDateTime());
        await ProblemAssert.ReadAsync(await ana.PostAsJsonAsync(path + "/reopen",
            new { rowVersion = Version(closed), reason = "Novo problema" }), HttpStatusCode.Conflict, "INVALID_TICKET_STATE");
        var history = await ana.GetFromJsonAsync<JsonElement>(path + "/history");
        Assert.Equal(4, history.GetProperty("totalCount").GetInt32());
        Assert.Equal("Confirmed", history.GetProperty("items")[3].GetProperty("action").GetString());
        var solutions = await carlos.GetFromJsonAsync<JsonElement>(path + "/solutions");
        Assert.Equal(4000, solutions.GetProperty("items")[0].GetProperty("resolution").GetString()!.Length);
    }

    [Fact]
    public async Task Administrative_close_requires_an_inactive_requester_and_records_the_admin()
    {
        using var ana = await api.Login();
        using var carlos = await api.Login("carlos");
        using var admin = await api.Login("marina");
        var claimed = await Change(carlos, await Open(ana), "claim", "InProgress");
        var resolved = await Change(carlos, claimed, "resolve", "Resolved", resolution: "Rede restaurada");
        var path = PathOf(resolved);
        var payload = new { rowVersion = Version(resolved), reason = "Desligamento" };
        await ProblemAssert.ReadAsync(await admin.PostAsJsonAsync(path + "/administrative-close", payload),
            HttpStatusCode.Conflict, "INVALID_TICKET_STATE");
        await WhileInactive("ana", async () =>
        {
            await ProblemAssert.ReadAsync(await ana.PostAsJsonAsync(path + "/confirm", payload),
                HttpStatusCode.Unauthorized, "INVALID_TOKEN");
            await Change(admin, resolved, "administrative-close", "Closed", payload.reason);
            var history = await admin.GetFromJsonAsync<JsonElement>(path + "/history");
            Assert.Equal(4, history.GetProperty("totalCount").GetInt32());
            var last = history.GetProperty("items")[3];
            Assert.Equal("AdministrativelyClosed", last.GetProperty("action").GetString());
            Assert.Equal(await Id(admin), last.GetProperty("actor").GetProperty("id").GetInt64());
            Assert.Equal(payload.reason, last.GetProperty("reason").GetString());
            var detail = await admin.GetFromJsonAsync<JsonElement>(path);
            Assert.Equal(last.GetProperty("createdAt").GetDateTime(), detail.GetProperty("closedAt").GetDateTime());
        });
    }

    [Fact]
    public async Task Cancellation_is_final_and_does_not_set_closed_at()
    {
        using var ana = await api.Login();
        using var carlos = await api.Login("carlos");
        var cancelled = await Change(ana, await Open(ana), "cancel", "Cancelled", new string('x', 1000));
        var path = PathOf(cancelled);
        await ProblemAssert.ReadAsync(await carlos.PostAsJsonAsync(path + "/claim",
            new { rowVersion = Version(cancelled) }), HttpStatusCode.Conflict, "INVALID_TICKET_STATE");
        var detail = await ana.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("closedAt").ValueKind);
        Assert.Equal(Version(cancelled), Version(detail));
        var history = await ana.GetFromJsonAsync<JsonElement>(path + "/history");
        Assert.Equal(2, history.GetProperty("totalCount").GetInt32());
        Assert.Equal("Cancelled", history.GetProperty("items")[1].GetProperty("action").GetString());
        var solutions = await ana.GetFromJsonAsync<JsonElement>(path + "/solutions");
        Assert.Empty(solutions.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Inaccessible_tickets_and_invalid_payloads_never_create_events()
    {
        using var ana = await api.Login();
        using var bruno = await api.Login("bruno");
        using var carlos = await api.Login("carlos");
        using var lia = await api.Login("lia");
        using var admin = await api.Login("marina");
        var opened = await Open(ana);
        var path = PathOf(opened);
        var claimed = await Change(carlos, opened, "claim", "InProgress");
        var rowVersion = Version(claimed);
        foreach (var invalid in new object[] { new { rowVersion }, new { rowVersion, resolution = "  " },
                     new { rowVersion, resolution = new string('x', 4001) }, new { resolution = "Cabo novo" },
                     new { rowVersion = "abc", resolution = "Cabo novo" } })
            await ProblemAssert.ReadAsync(await carlos.PostAsJsonAsync(path + "/resolve", invalid),
                HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        foreach (var client in new[] { ana, admin, lia })
            await ProblemAssert.ReadAsync(await client.PostAsJsonAsync(path + "/resolve",
                new { rowVersion = Version(opened), resolution = "Cabo novo" }), HttpStatusCode.Forbidden, "FORBIDDEN");
        var resolved = await Change(carlos, claimed, "resolve", "Resolved", resolution: "Cabo novo");
        rowVersion = Version(resolved);
        await ProblemAssert.ReadAsync(await bruno.GetAsync(path + "/solutions"),
            HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
        foreach (var filter in new[] { "page=0", "pageSize=101" })
            await ProblemAssert.ReadAsync(await ana.GetAsync(path + "/solutions?" + filter),
                HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        foreach (var action in new[] { "confirm", "reopen", "cancel", "administrative-close" })
        {
            var payload = new { rowVersion, reason = "Teste" };
            await ProblemAssert.ReadAsync(await bruno.PostAsJsonAsync(path + "/" + action, payload),
                HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
            await ProblemAssert.ReadAsync(await lia.PostAsJsonAsync(path + "/" + action, payload),
                HttpStatusCode.Forbidden, "FORBIDDEN");
        }
        foreach (var action in new[] { "cancel", "reopen", "administrative-close" })
        {
            var client = action == "administrative-close" ? admin : ana;
            foreach (var reason in new[] { "  ", new string('x', 1001) })
                await ProblemAssert.ReadAsync(await client.PostAsJsonAsync(path + "/" + action, new { rowVersion, reason }),
                    HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        }
        await ProblemAssert.ReadAsync(await ana.PostAsJsonAsync(path + "/confirm", new { rowVersion = Version(claimed) }),
            HttpStatusCode.Conflict, "TICKET_VERSION_CONFLICT");
        var detail = await ana.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(rowVersion, Version(detail));
        var history = await ana.GetFromJsonAsync<JsonElement>(path + "/history");
        Assert.Equal(3, history.GetProperty("totalCount").GetInt32());
    }

    [Theory]
    [InlineData("cancel", "claim", 2)]
    [InlineData("transfer", "resolve", 3)]
    [InlineData("confirm", "reopen", 4)]
    [InlineData("resolve", "resolve", 3)]
    public async Task Competing_changes_commit_a_single_event_and_no_duplicate_solutions(
        string first, string second, int expectedEvents)
    {
        using var ana = await api.Login();
        using var carlos = await api.Login("carlos");
        using var admin = await api.Login("marina");
        using var lia = await api.Login("lia");
        var ticket = await Open(ana);
        if (first != "cancel")
            ticket = await Change(carlos, ticket, "claim", "InProgress");
        if (first == "confirm")
            ticket = await Change(carlos, ticket, "resolve", "Resolved", resolution: "Cabo novo");

        var path = PathOf(ticket);
        var rowVersion = Version(ticket);
        var liaId = await Id(lia);
        Task<HttpResponseMessage> Send(string action) => action switch
        {
            "cancel" or "reopen" => ana.PostAsJsonAsync(path + "/" + action, new { rowVersion, reason = "Revisão" }),
            "confirm" => ana.PostAsJsonAsync(path + "/confirm", new { rowVersion }),
            "claim" => carlos.PostAsJsonAsync(path + "/claim", new { rowVersion }),
            "transfer" => admin.PostAsJsonAsync(path + "/transfer", new { rowVersion, assigneeId = liaId, reason = "Turno" }),
            "resolve" => carlos.PostAsJsonAsync(path + "/resolve", new { rowVersion, resolution = "Rede restaurada" }),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };

        var results = await Task.WhenAll(Send(first), Send(second));
        var winner = Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        var loser = Assert.Single(results, r => r != winner);
        var updated = await winner.Content.ReadFromJsonAsync<JsonElement>();
        var wasTransferred = first == "transfer" && updated.GetProperty("status").GetString() == "InProgress";
        if (wasTransferred)
            await ProblemAssert.ReadAsync(loser, HttpStatusCode.Forbidden, "FORBIDDEN");
        else
            await ProblemAssert.ReadAsync(loser, HttpStatusCode.Conflict, "TICKET_VERSION_CONFLICT");

        var history = await ana.GetFromJsonAsync<JsonElement>(path + "/history");
        Assert.Equal(expectedEvents, history.GetProperty("totalCount").GetInt32());
        var last = history.GetProperty("items")[expectedEvents - 1];
        Assert.Equal(updated.GetProperty("status").GetString(), last.GetProperty("toStatus").GetString());
        var solutions = await ana.GetFromJsonAsync<JsonElement>(path + "/solutions");
        var expectedSolutions = first == "cancel" || wasTransferred ? 0 : 1;
        Assert.Equal(expectedSolutions, solutions.GetProperty("totalCount").GetInt32());
        Assert.Equal(Version(updated), Version(await ana.GetFromJsonAsync<JsonElement>(path)));
    }

    [Fact]
    public async Task Failed_solution_insert_rolls_back_the_ticket_version_owner_and_history()
    {
        using var ana = await api.Login();
        using var carlos = await api.Login("carlos");
        var claimed = await Change(carlos, await Open(ana), "claim", "InProgress");
        var path = PathOf(claimed);
        await api.WithDb(async db =>
        {
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE TicketSolutions WITH NOCHECK ADD CONSTRAINT TestRejectSolution CHECK (Content <> N'Rollback')");
            try
            {
                var error = await carlos.PostAsJsonAsync(path + "/resolve",
                    new { rowVersion = Version(claimed), resolution = "Rollback" });
                await ProblemAssert.ReadAsync(error, HttpStatusCode.InternalServerError, "INTERNAL_ERROR");
                var current = await ana.GetFromJsonAsync<JsonElement>(path);
                Assert.Equal(Version(claimed), Version(current));
                Assert.Equal("InProgress", current.GetProperty("status").GetString());
                Assert.Equal(await Id(carlos), current.GetProperty("assignee").GetProperty("id").GetInt64());
                var history = await ana.GetFromJsonAsync<JsonElement>(path + "/history");
                Assert.Equal(2, history.GetProperty("totalCount").GetInt32());
                var solutions = await ana.GetFromJsonAsync<JsonElement>(path + "/solutions");
                Assert.Equal(0, solutions.GetProperty("totalCount").GetInt32());
            }
            finally
            {
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE TicketSolutions DROP CONSTRAINT TestRejectSolution");
            }
        });
    }

    [Fact]
    public async Task Every_lifecycle_write_requires_a_version_and_an_eligible_state()
    {
        using var ana = await api.Login();
        using var admin = await api.Login("marina");
        using var tech = await api.Login("carlos");
        var opened = await Open(ana);
        var path = PathOf(opened);
        var claimed = await Change(tech, opened, "claim", "InProgress");

        async Task CheckVersion(HttpClient client, string action, object missing)
        {
            await ProblemAssert.ReadAsync(await client.PostAsJsonAsync(path + "/" + action, missing),
                HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        }

        var reason = new { reason = "Motivo informado" };
        await CheckVersion(ana, "cancel", reason);
        await CheckVersion(ana, "reopen", reason);
        await CheckVersion(ana, "confirm", new { });
        await CheckVersion(admin, "administrative-close", reason);
        await CheckVersion(tech, "resolve", new { resolution = "Cabo novo" });

        var body = new { rowVersion = Version(claimed), reason = "Motivo informado" };
        foreach (var action in new[] { "cancel", "confirm", "reopen" })
            await ProblemAssert.ReadAsync(await ana.PostAsJsonAsync(path + "/" + action, body),
                HttpStatusCode.Conflict, "INVALID_TICKET_STATE");

        await WhileInactive("ana", async () =>
        {
            await ProblemAssert.ReadAsync(await admin.PostAsJsonAsync(path + "/administrative-close", body),
                HttpStatusCode.Conflict, "INVALID_TICKET_STATE");
            var current = await admin.GetFromJsonAsync<JsonElement>(path);
            Assert.Equal(Version(claimed), Version(current));
            Assert.Equal("InProgress", current.GetProperty("status").GetString());
            var history = await admin.GetFromJsonAsync<JsonElement>(path + "/history");
            Assert.Equal(2, history.GetProperty("totalCount").GetInt32());
        });
    }
}
