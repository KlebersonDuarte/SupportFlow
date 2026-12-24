using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace SupportFlow.IntegrationTests;

[Collection("api")]
public class RepeatedOpeningTests(ApiFixture api)
{
    private const string Path = "/api/v1/tickets";
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    [Fact]
    public async Task Repeated_key_returns_the_original_ticket_without_opening_another()
    {
        using var client = await api.Login();
        var category = await OpeningTests.ActiveCategory(client);
        var key = Guid.NewGuid().ToString();
        var before = await CountTickets();

        using var first = await Open(client, key, category);
        using var second = await Open(client, key, category);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(await Protocol(first), await Protocol(second));
        Assert.Equal(before + 1, await CountTickets());
    }

    [Fact]
    public async Task Simultaneous_attempts_with_one_key_open_one_ticket()
    {
        using var client = await api.Login();
        var category = await OpeningTests.ActiveCategory(client);
        var key = Guid.NewGuid().ToString();
        var before = await CountTickets();

        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Open(client, key, category)));

        Assert.Single(answers, a => a.StatusCode == HttpStatusCode.Created);
        Assert.Equal(7, answers.Count(a => a.StatusCode == HttpStatusCode.OK));
        Assert.Single((await Task.WhenAll(answers.Select(Protocol))).Distinct());
        Assert.Equal(before + 1, await CountTickets());
    }

    [Fact]
    public async Task Repeated_files_are_stored_once()
    {
        using var client = await api.Login();
        var category = await OpeningTests.ActiveCategory(client);
        var key = Guid.NewGuid().ToString();

        using var first = await Open(client, key, category, Png);
        var stored = Directory.GetFiles(api.StoragePath).Length;
        using var second = await Open(client, key, category, Png);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(stored, Directory.GetFiles(api.StoragePath).Length);
        var attachments = await client.GetFromJsonAsync<JsonElement>($"{Path}/{await Protocol(first)}/attachments");
        Assert.Equal(1, attachments.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task Key_with_other_content_is_refused()
    {
        using var client = await api.Login();
        var category = await OpeningTests.ActiveCategory(client);
        var key = Guid.NewGuid().ToString();
        using var first = await Open(client, key, category);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var before = await CountTickets();

        using var otherTitle = await Open(client, key, category, title: "Outro assunto");
        using var otherFiles = await Open(client, key, category, Png);

        await ProblemAssert.ReadAsync(otherTitle, HttpStatusCode.Conflict, "IDEMPOTENCY_KEY_REUSED");
        await ProblemAssert.ReadAsync(otherFiles, HttpStatusCode.Conflict, "IDEMPOTENCY_KEY_REUSED");
        Assert.Equal(await Protocol(first), await Protocol(otherTitle));
        Assert.Equal(await Protocol(first), await Protocol(otherFiles));
        Assert.Equal(before, await CountTickets());
    }

    [Fact]
    public async Task Same_key_of_another_requester_opens_another_ticket()
    {
        using var ana = await api.Login();
        using var bruno = await api.Login("bruno");
        var category = await OpeningTests.ActiveCategory(ana);
        var key = Guid.NewGuid().ToString();

        using var first = await Open(ana, key, category);
        using var second = await Open(bruno, key, category);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.NotEqual(await Protocol(first), await Protocol(second));
    }

    [Fact]
    public async Task Refused_opening_does_not_spend_the_key()
    {
        using var client = await api.Login();
        var key = Guid.NewGuid().ToString();

        using var refused = await Open(client, key, int.MaxValue);
        using var accepted = await Open(client, key, await OpeningTests.ActiveCategory(client));

        await ProblemAssert.ReadAsync(refused, HttpStatusCode.UnprocessableEntity, "INVALID_CATEGORY");
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
    }

    [Fact]
    public async Task Repeated_key_still_finds_a_changed_ticket_of_a_deactivated_category()
    {
        using var client = await api.Login();
        using var admin = await api.Login("marina");
        var category = await OpeningTests.ActiveCategory(client);
        var key = Guid.NewGuid().ToString();
        using var first = await Open(client, key, category);
        var ticket = await first.Content.ReadFromJsonAsync<JsonElement>();
        var protocol = ticket.GetProperty("protocol").GetString();
        using var cancelled = await client.PostAsJsonAsync($"{Path}/{protocol}/cancel",
            new { rowVersion = ticket.GetProperty("rowVersion").GetString(), reason = "Teste" });
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        using var deactivated = await admin.PostAsync($"/api/v1/admin/categories/{category}/deactivate", null);
        Assert.Equal(HttpStatusCode.NoContent, deactivated.StatusCode);

        using var second = await Open(client, key, category);
        using var restored = await admin.PostAsync($"/api/v1/admin/categories/{category}/activate", null);
        Assert.Equal(HttpStatusCode.NoContent, restored.StatusCode);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var found = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(protocol, found.GetProperty("protocol").GetString());
        Assert.Equal("Cancelled", found.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Malformed_key_is_refused_instead_of_ignored()
    {
        using var client = await api.Login();
        var before = await CountTickets();

        using var response = await Open(client, "not-a-key", await OpeningTests.ActiveCategory(client));

        await ProblemAssert.ReadAsync(response, HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        Assert.Equal(before, await CountTickets());
    }

    private static async Task<HttpResponseMessage> Open(
        HttpClient client, string key, int categoryId, byte[]? file = null, string title = "Extintor vencido")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Path);
        request.Headers.Add("Idempotency-Key", key);
        if (file is null)
        {
            request.Content = JsonContent.Create(new { title, description = "Reprovado na vistoria", categoryId });
            return await client.SendAsync(request);
        }

        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        request.Content = new MultipartFormDataContent
        {
            { new StringContent(title), "title" },
            { new StringContent("Reprovado na vistoria"), "description" },
            { new StringContent(categoryId.ToString()), "categoryId" },
            { content, "files", "foto.png" }
        };
        return await client.SendAsync(request);
    }

    private static async Task<string> Protocol(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("protocol").GetString()!;

    private async Task<int> CountTickets()
    {
        var count = 0;
        await api.WithDb(async db => count = await db.Tickets.CountAsync());
        return count;
    }
}
