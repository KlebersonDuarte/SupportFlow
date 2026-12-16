using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SupportFlow.Core;

namespace SupportFlow.IntegrationTests;

[Collection("api")]
public class TicketOperationTests(ApiFixture api)
{
    private const string Root = "/api/v1/tickets";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Competing_writers_commit_exactly_one_event(bool useAdmin)
    {
        using var carlos = await api.Login("carlos");
        using var lia = await api.Login("lia");
        using var admin = await api.Login("marina");
        var ticket = await Open();
        var path = PathOf(ticket);
        var rowVersion = Version(ticket);
        var assigneeId = await Id(lia);

        var responses = await Task.WhenAll(
            carlos.PostAsJsonAsync(path + "/claim", new { rowVersion }),
            useAdmin ? admin.PostAsJsonAsync(path + "/assign", new { assigneeId, rowVersion })
                : lia.PostAsJsonAsync(path + "/claim", new { rowVersion }));

        var winner = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        var loser = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        await ProblemAssert.ReadAsync(loser, HttpStatusCode.Conflict, "TICKET_VERSION_CONFLICT");
        var result = await Success(winner, ticket);
        var history = await admin.GetFromJsonAsync<JsonElement>(path + "/history");
        Assert.Equal(2, history.GetProperty("totalCount").GetInt32());
        var change = history.GetProperty("items")[1];
        Assert.Equal(result.GetProperty("assignee").GetProperty("id").GetInt64(),
            change.GetProperty("toAssignee").GetProperty("id").GetInt64());
        var current = await admin.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(Version(result), Version(current));
    }

    [Fact]
    public async Task History_failure_rolls_back_assignment_and_version()
    {
        var ticket = await Open();
        var path = PathOf(ticket);
        using var tech = await api.Login("carlos");
        await api.WithDb(async db =>
        {
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE TicketHistory WITH NOCHECK ADD CONSTRAINT TestRejectClaim CHECK (SequenceNumber <> 2)");
            try
            {
                var failed = await tech.PostAsJsonAsync(path + "/claim", new { rowVersion = Version(ticket) });
                await ProblemAssert.ReadAsync(failed, HttpStatusCode.InternalServerError, "INTERNAL_ERROR");
                var current = await tech.GetFromJsonAsync<JsonElement>(path);
                Assert.Equal(Version(ticket), Version(current));
                Assert.Equal("Open", current.GetProperty("status").GetString());
                Assert.Equal(JsonValueKind.Null, current.GetProperty("assignee").ValueKind);
                var history = await tech.GetFromJsonAsync<JsonElement>(path + "/history");
                Assert.Equal(1, history.GetProperty("totalCount").GetInt32());
            }
            finally
            {
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE TicketHistory DROP CONSTRAINT TestRejectClaim");
            }
        });
    }

    [Fact]
    public async Task Cannot_assign_to_inactive_technician_or_change_to_inactive_category()
    {
        using var admin = await api.Login("marina");
        using var tech = await api.Login("carlos");
        var ticket = await Open();
        var path = PathOf(ticket);
        await api.WithDb(async db =>
        {
            var inactive = new User
            {
                Email = "inactive@example.com", FullName = "Inativo", Role = Role.Technician, IsActive = false
            };
            db.Users.Add(inactive);
            await db.SaveChangesAsync();
            var rowVersion = Version(ticket);
            var response = await admin.PostAsJsonAsync(path + "/assign", new { rowVersion, assigneeId = inactive.Id });
            await ProblemAssert.ReadAsync(response, HttpStatusCode.UnprocessableEntity, "INVALID_ASSIGNEE");
            var claimed = await Success(await tech.PostAsJsonAsync(path + "/claim", new { rowVersion }), ticket);
            var category = await db.Categories.SingleAsync(c => !c.IsActive);
            var request = new { rowVersion = Version(claimed), categoryId = category.Id };
            await ProblemAssert.ReadAsync(await tech.PatchAsJsonAsync(path + "/category", request),
                HttpStatusCode.UnprocessableEntity, "INVALID_CATEGORY");
        });
    }

    private async Task<JsonElement> Open()
    {
        using var owner = await api.Login();
        return await OpeningTests.Open(owner, await OpeningTests.ActiveCategory(owner));
    }

    private static async Task<long> Id(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetInt64();

    private static string PathOf(JsonElement ticket) => Root + "/" + ticket.GetProperty("protocol").GetString();
    private static string Version(JsonElement ticket) => ticket.GetProperty("rowVersion").GetString()!;

    private static async Task<JsonElement> Success(HttpResponseMessage response, JsonElement previous)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(PathOf(previous), PathOf(updated));
        Assert.NotEqual(Version(previous), Version(updated));
        Assert.Equal(8, updated.GetProperty("rowVersion").GetBytesFromBase64().Length);
        return updated;
    }

    [Fact]
    public async Task Claim_classify_transfer_return_and_assign_preserve_history_and_invalidate_stale_versions()
    {
        using var carlos = await api.Login("carlos");
        using var lia = await api.Login("lia");
        using var admin = await api.Login("marina");
        var carlosId = await Id(carlos);
        var liaId = await Id(lia);
        var ticket = await Open();
        var path = PathOf(ticket);
        var initialVersion = Version(ticket);

        var claimed = await Success(await carlos.PostAsJsonAsync(path + "/claim", new { rowVersion = initialVersion }), ticket);
        Assert.Equal("InProgress", claimed.GetProperty("status").GetString());
        Assert.Equal(carlosId, claimed.GetProperty("assignee").GetProperty("id").GetInt64());
        var categories = await carlos.GetFromJsonAsync<JsonElement[]>("/api/v1/categories");
        var categoryId = categories![1].GetProperty("id").GetInt32();
        var classified = await Success(await carlos.PatchAsJsonAsync(path + "/category",
            new { categoryId, rowVersion = Version(claimed) }), claimed);
        var urgent = await Success(await carlos.PatchAsJsonAsync(path + "/priority",
            new { priority = "High", reason = "Sem alternativa", rowVersion = Version(classified) }), classified);
        var transferred = await Success(await admin.PostAsJsonAsync(path + "/transfer",
            new { assigneeId = liaId, reason = "Turno", rowVersion = Version(urgent) }), urgent);
        Assert.Equal(liaId, transferred.GetProperty("assignee").GetProperty("id").GetInt64());

        var filtered = await admin.GetFromJsonAsync<JsonElement>(
            $"{Root}?assigneeId={liaId}&status=InProgress&priority=High&categoryId={categoryId}&search={path.Split('/').Last()}");
        Assert.Equal(1, filtered.GetProperty("totalCount").GetInt32());
        await ProblemAssert.ReadAsync(await carlos.PostAsJsonAsync(path + "/return-to-queue",
            new { reason = "Turno", rowVersion = Version(urgent) }), HttpStatusCode.Forbidden, "FORBIDDEN");
        var returned = await Success(await lia.PostAsJsonAsync(path + "/return-to-queue",
            new { reason = "Revisão", rowVersion = Version(transferred) }), transferred);
        Assert.Equal(JsonValueKind.Null, returned.GetProperty("assignee").ValueKind);
        Assert.Equal("Open", returned.GetProperty("status").GetString());
        Assert.Equal("High", returned.GetProperty("priority").GetString());
        Assert.Equal(categoryId, returned.GetProperty("category").GetProperty("id").GetInt32());

        await ProblemAssert.ReadAsync(await carlos.PostAsJsonAsync(path + "/claim", new { rowVersion = initialVersion }),
            HttpStatusCode.Conflict, "TICKET_VERSION_CONFLICT");
        var assigned = await Success(await admin.PostAsJsonAsync(path + "/assign",
            new { assigneeId = carlosId, rowVersion = Version(returned) }), returned);
        var detail = await admin.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(ticket.GetProperty("createdAt").GetDateTime(), detail.GetProperty("createdAt").GetDateTime());
        Assert.Equal(Version(assigned), Version(detail));
        var history = await admin.GetFromJsonAsync<JsonElement>(path + "/history");
        var items = history.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { "Created", "Claimed", "CategoryChanged", "PriorityChanged", "Transferred",
            "ReturnedToQueue", "Assigned" }, items.Select(e => e.GetProperty("action").GetString()));
        Assert.Equal(Enumerable.Range(1, 7), items.Select(e => e.GetProperty("sequenceNumber").GetInt32()));
        Assert.Equal(await Id(admin), items[4].GetProperty("actor").GetProperty("id").GetInt64());
        Assert.Equal(carlosId, items[4].GetProperty("fromAssignee").GetProperty("id").GetInt64());
        Assert.Equal(liaId, items[4].GetProperty("toAssignee").GetProperty("id").GetInt64());
        Assert.Equal("Turno", items[4].GetProperty("reason").GetString());
        Assert.Equal("Normal", items[3].GetProperty("fromPriority").GetString());
        Assert.Equal("High", items[3].GetProperty("toPriority").GetString());
        Assert.Equal("Sem alternativa", items[3].GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Policy_violations_do_not_modify_the_ticket()
    {
        using var carlos = await api.Login("carlos");
        using var lia = await api.Login("lia");
        using var admin = await api.Login("marina");
        using var owner = await api.Login();
        using var other = await api.Login("bruno");
        var ticket = await Open();
        var path = PathOf(ticket);
        var rowVersion = Version(ticket);
        await ProblemAssert.ReadAsync(await other.PostAsJsonAsync(path + "/claim", new { rowVersion }),
            HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
        foreach (var client in new[] { admin, owner })
            await ProblemAssert.ReadAsync(await client.PostAsJsonAsync(path + "/claim", new { rowVersion }),
                HttpStatusCode.Forbidden, "FORBIDDEN");
        foreach (var assigneeId in new[] { await Id(admin), await Id(owner), long.MaxValue })
            await ProblemAssert.ReadAsync(await admin.PostAsJsonAsync(path + "/assign", new { assigneeId, rowVersion }),
                HttpStatusCode.UnprocessableEntity, "INVALID_ASSIGNEE");

        var claimed = await Success(await carlos.PostAsJsonAsync(path + "/claim", new { rowVersion }), ticket);
        rowVersion = Version(claimed);
        await ProblemAssert.ReadAsync(await lia.PostAsJsonAsync(path + "/claim", new { rowVersion }),
            HttpStatusCode.Conflict, "INVALID_TICKET_STATE");
        await ProblemAssert.ReadAsync(await admin.PostAsJsonAsync(path + "/transfer",
            new { rowVersion, assigneeId = await Id(carlos), reason = "Mesmo técnico" }),
            HttpStatusCode.UnprocessableEntity, "INVALID_ASSIGNEE");
        await ProblemAssert.ReadAsync(await lia.PatchAsJsonAsync(path + "/priority",
            new { rowVersion, priority = "High", reason = "Bloqueio" }), HttpStatusCode.Forbidden, "FORBIDDEN");
        await ProblemAssert.ReadAsync(await carlos.PatchAsJsonAsync(path + "/category",
            new { rowVersion, categoryId = int.MaxValue }), HttpStatusCode.UnprocessableEntity, "INVALID_CATEGORY");
        var after = await admin.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(rowVersion, Version(after));
        var history = await admin.GetFromJsonAsync<JsonElement>(path + "/history");
        Assert.Equal(2, history.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task Return_and_classification_require_an_in_progress_ticket_and_its_assigned_technician()
    {
        using var carlos = await api.Login("carlos");
        using var lia = await api.Login("lia");
        using var admin = await api.Login("marina");
        using var requester = await api.Login();
        var ticket = await Open();
        var path = PathOf(ticket);
        var categories = await carlos.GetFromJsonAsync<JsonElement[]>("/api/v1/categories");
        var categoryId = categories![1].GetProperty("id").GetInt32();

        async Task AssertRejected(HttpClient client, string rowVersion, HttpStatusCode status, string code)
        {
            await ProblemAssert.ReadAsync(await client.PostAsJsonAsync(path + "/return-to-queue",
                new { rowVersion, reason = "Redistribuição" }), status, code);
            await ProblemAssert.ReadAsync(await client.PatchAsJsonAsync(path + "/category",
                new { rowVersion, categoryId }), status, code);
            await ProblemAssert.ReadAsync(await client.PatchAsJsonAsync(path + "/priority",
                new { rowVersion, priority = "High", reason = "Bloqueio" }), status, code);
        }

        await AssertRejected(carlos, Version(ticket), HttpStatusCode.Conflict, "INVALID_TICKET_STATE");
        var claimed = await Success(await carlos.PostAsJsonAsync(path + "/claim",
            new { rowVersion = Version(ticket) }), ticket);
        foreach (var client in new[] { lia, admin, requester })
            await AssertRejected(client, Version(claimed), HttpStatusCode.Forbidden, "FORBIDDEN");

        var detail = await carlos.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(Version(claimed), Version(detail));
        var history = await carlos.GetFromJsonAsync<JsonElement>(path + "/history");
        Assert.Equal(2, history.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task Missing_or_malformed_versions_and_invalid_reasons_are_rejected()
    {
        using var tech = await api.Login("carlos");
        var ticket = await Open();
        var path = PathOf(ticket);
        foreach (var body in new object[] { new { }, new { rowVersion = "not-base64" }, new { rowVersion = "AA==" } })
            await ProblemAssert.ReadAsync(await tech.PostAsJsonAsync(path + "/claim", body),
                HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        var claimed = await Success(await tech.PostAsJsonAsync(path + "/claim", new { rowVersion = Version(ticket) }), ticket);
        foreach (string reason in new[] { "  ", new string('x', 1001) })
            await ProblemAssert.ReadAsync(await tech.PostAsJsonAsync(path + "/return-to-queue",
                new { reason, rowVersion = Version(claimed) }), HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        await ProblemAssert.ReadAsync(await tech.PatchAsJsonAsync(path + "/priority",
            new { priority = "High", rowVersion = Version(claimed) }), HttpStatusCode.BadRequest, "VALIDATION_ERROR");
    }
}
