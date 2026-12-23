using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SupportFlow.Core;
using SupportFlow.Infrastructure;

namespace SupportFlow.IntegrationTests;

[Collection("api")]
public class ConversationTests(ApiFixture api)
{
    private const string Root = "/api/v1/tickets";
    private sealed record Part(string Name, string Type, byte[] Bytes);
    private static readonly Part Png = new("rede.png", "image/png", Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));

    private static Part Pdf(int length = 512)
    {
        const string start = "%PDF-1.4\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n";
        const string pages = "2 0 obj\n<< /Type /Pages /Kids [] /Count 0 >>\nendobj\n";
        var offset = start.Length + pages.Length;
        var body = start + pages + $"xref\n0 3\n0000000000 65535 f \n0000000009 00000 n \n{start.Length:D10} 00000 n \n"
            + "trailer\n<< /Size 3 /Root 1 0 R >>\n";
        var end = $"\nstartxref\n{offset}\n%%EOF\n";
        return new("teste.pdf", "application/pdf", Encoding.ASCII.GetBytes(body.PadRight(length - end.Length) + end));
    }

    private static MultipartFormDataContent Form(int? categoryId, params Part[] files)
    {
        var form = new MultipartFormDataContent();
        if (categoryId is int category)
        {
            form.Add(new StringContent("Falha na rede"), "title");
            form.Add(new StringContent("Sem sinal"), "description");
            form.Add(new StringContent(category.ToString()), "categoryId");
        }
        else form.Add(new StringContent(" Evidências "), "content");
        foreach (var part in files)
        {
            var content = new ByteArrayContent(part.Bytes);
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(part.Type);
            form.Add(content, "files", part.Name);
        }
        return form;
    }

    private static async Task<JsonElement> Created(HttpClient client, string path, HttpContent form)
    {
        using var result = await client.PostAsync(path, form);
        Assert.Equal(HttpStatusCode.Created, result.StatusCode);
        return await result.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string PathOf(JsonElement ticket) => Root + "/" + ticket.GetProperty("protocol").GetString();
    private static string Version(JsonElement ticket) => ticket.GetProperty("rowVersion").GetString()!;
    private static async Task<JsonElement> Open(HttpClient client) =>
        await OpeningTests.Open(client, await OpeningTests.ActiveCategory(client));

    private static async Task<JsonElement> Claim(HttpClient tech, JsonElement ticket)
    {
        using var result = await tech.PostAsJsonAsync(PathOf(ticket) + "/claim", new { rowVersion = Version(ticket) });
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        return await result.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Multipart_ticket_location_resolves_on_the_callers_origin()
    {
        using var client = await api.Login();
        using var form = Form(await OpeningTests.ActiveCategory(client), Png);
        using var response = await client.PostAsync(Root, form);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        var location = response.Headers.Location;
        Assert.NotNull(location);
        Assert.Equal(PathOf(created), location.OriginalString);
        var saved = await client.GetFromJsonAsync<JsonElement>(location);
        Assert.Equal(PathOf(created), PathOf(saved));
    }

    [Fact]
    public async Task Closed_ticket_preserves_two_resolutions_private_file_and_history_on_a_fresh_host()
    {
        using var ana = await api.Login();
        using var bruno = await api.Login("bruno");
        using var carlos = await api.Login("carlos");
        using var lia = await api.Login("lia");
        using var upload = Form(await OpeningTests.ActiveCategory(ana), Png);
        var opened = await Created(ana, Root, upload);
        var path = PathOf(opened);
        var attachments = await ana.GetFromJsonAsync<JsonElement>(path + "/attachments");
        var file = Assert.Single(attachments.GetProperty("items").EnumerateArray());
        var download = path + "/attachments/" + file.GetProperty("id").GetInt64();
        Assert.Equal(HttpStatusCode.NotFound, (await bruno.GetAsync(download)).StatusCode);

        var claimed = await Claim(carlos, opened);
        using var note = await carlos.PostAsJsonAsync(path + "/comments", new { content = "Falha no cabo" });
        Assert.Equal(HttpStatusCode.Created, note.StatusCode);
        var high = await carlos.PatchAsJsonAsync(path + "/priority",
            new { priority = "High", reason = "Setor sem rede", rowVersion = Version(claimed) });
        high.EnsureSuccessStatusCode();
        var returned = await TicketLifecycleTests.Change(carlos, await high.Content.ReadFromJsonAsync<JsonElement>(),
            "return-to-queue", "Open", "Troca de turno");
        var taken = await Claim(lia, returned);
        var conversation = await lia.GetFromJsonAsync<JsonElement>(path + "/comments");
        Assert.Equal("Falha no cabo", conversation.GetProperty("items")[0].GetProperty("content").GetString());
        var denied = await carlos.PostAsJsonAsync(path + "/comments", new { content = "Resposta tardia" });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var first = await TicketLifecycleTests.Change(lia, taken, "resolve", "Resolved", resolution: "Cabo trocado");
        var reopened = await TicketLifecycleTests.Change(ana, first, "reopen", "InProgress", "Ainda sem rede");
        var second = await TicketLifecycleTests.Change(lia, reopened, "resolve", "Resolved", resolution: "Porta trocada");
        var closed = await TicketLifecycleTests.Change(ana, second, "confirm", "Closed");

        using var nextHost = api.WithWebHostBuilder(_ => { });
        using var reader = nextHost.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        reader.DefaultRequestHeaders.Authorization = ana.DefaultRequestHeaders.Authorization;
        var detail = await reader.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(path, PathOf(detail));
        Assert.Equal("Closed", detail.GetProperty("status").GetString());
        Assert.Equal(Version(closed), Version(detail));
        var history = await reader.GetFromJsonAsync<JsonElement>(path + "/history");
        var events = history.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { "Created", "AttachmentsAdded", "Claimed", "Commented", "PriorityChanged",
            "ReturnedToQueue", "Claimed", "Resolved", "Reopened", "Resolved", "Confirmed" },
            events.Select(e => e.GetProperty("action").GetString()));
        Assert.Equal(Enumerable.Range(1, events.Length), events.Select(e => e.GetProperty("sequenceNumber").GetInt32()));
        Assert.Equal("Setor sem rede", events[4].GetProperty("reason").GetString());
        Assert.Equal("Troca de turno", events[5].GetProperty("reason").GetString());
        var solutions = await reader.GetFromJsonAsync<JsonElement>(path + "/solutions");
        Assert.Equal(new[] { "Cabo trocado", "Porta trocada" }, solutions.GetProperty("items")
            .EnumerateArray().Select(s => s.GetProperty("resolution").GetString()));
        Assert.Equal(Png.Bytes, await reader.GetByteArrayAsync(download));
        reader.DefaultRequestHeaders.Authorization = bruno.DefaultRequestHeaders.Authorization;
        foreach (var resource in new[] { path, path + "/history", path + "/solutions", path + "/comments",
                     path + "/attachments", download })
            Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(resource)).StatusCode);
    }

    [Fact]
    public async Task Opening_and_comments_keep_version_and_record_one_event_per_batch()
    {
        using var ana = await api.Login();
        using var tech = await api.Login("carlos");
        using var admin = await api.Login("marina");
        using var form = Form(await OpeningTests.ActiveCategory(ana), Pdf());
        var ticket = await Created(ana, Root, form);
        var path = PathOf(ticket);
        using var message = await ana.PostAsJsonAsync(path + "/comments", new { content = "Urgente" });
        Assert.Equal(HttpStatusCode.Created, message.StatusCode);
        var claim = await Claim(tech, ticket);
        using var reply = Form(null, Png, Pdf());
        var comment = await Created(tech, path + "/comments", reply);
        Assert.Equal("Evidências", comment.GetProperty("content").GetString());
        Assert.Equal(2, comment.GetProperty("attachments").GetArrayLength());
        var current = await admin.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(Version(claim), Version(current));
        Assert.Equal("InProgress", current.GetProperty("status").GetString());
        var history = await admin.GetFromJsonAsync<JsonElement>(path + "/history");
        Assert.Equal(new[] { "Created", "AttachmentsAdded", "Commented", "Claimed", "Commented", "AttachmentsAdded" },
            history.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("action").GetString()));
        var comments = await ana.GetFromJsonAsync<JsonElement>(path + "/comments?page=2&pageSize=1");
        Assert.Equal(2, comments.GetProperty("totalCount").GetInt32());
        var item = Assert.Single(comments.GetProperty("items").EnumerateArray());
        Assert.Equal(comment.GetProperty("id").GetInt64(), item.GetProperty("id").GetInt64());
        Assert.Equal(2, item.GetProperty("attachments").GetArrayLength());

        var list = await ana.GetFromJsonAsync<JsonElement>(path + "/attachments");
        Assert.DoesNotContain("storageKey", list.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sha256", list.GetRawText(), StringComparison.OrdinalIgnoreCase);
        var files = list.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(3, files.Length);
        Assert.Equal(JsonValueKind.Null, files[0].GetProperty("commentId").ValueKind);
        var png = Assert.Single(files, f => f.GetProperty("contentType").GetString() == Png.Type);
        Assert.Equal(item.GetProperty("id").GetInt64(), png.GetProperty("commentId").GetInt64());
        var id = png.GetProperty("id").GetInt64();
        using var download = await ana.GetAsync(path + "/attachments/" + id);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(Png.Bytes, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal(Png.Type, download.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
        await api.WithDb(async db =>
        {
            var saved = await db.TicketAttachments.SingleAsync(a => a.Id == id);
            Assert.Equal(SHA256.HashData(Png.Bytes), saved.Sha256Hash);
        });
    }

    [Fact]
    public async Task A_failed_batch_never_publishes_part_of_an_opening_or_comment()
    {
        using var ana = await api.Login();
        var category = await OpeningTests.ActiveCategory(ana);
        var path = PathOf(await Open(ana));
        var initialFiles = Directory.GetFiles(api.StoragePath).Order().ToArray();
        await api.WithDb(async db =>
        {
            var tickets = await db.Tickets.CountAsync();
            var events = await db.TicketHistory.CountAsync();
            foreach (var bad in new[]
            {
                Png with { Bytes = [] }, Png with { Name = "text.exe" }, Png with { Type = "image/jpeg" },
                Png with { Bytes = Pdf().Bytes }, Png with { Bytes = Png.Bytes[..10] }
            })
            {
                using var opening = Form(category, Png, bad);
                await ProblemAssert.ReadAsync(await ana.PostAsync(Root, opening),
                    HttpStatusCode.UnprocessableEntity, "INVALID_FILE");
                using var comment = Form(null, Png, bad);
                await ProblemAssert.ReadAsync(await ana.PostAsync(path + "/comments", comment),
                    HttpStatusCode.UnprocessableEntity, "INVALID_FILE");
            }
            Assert.Equal(tickets, await db.Tickets.CountAsync());
            Assert.Equal(events, await db.TicketHistory.CountAsync());
            Assert.Equal(initialFiles, Directory.GetFiles(api.StoragePath).Order().ToArray());
        });
        var page = await ana.GetFromJsonAsync<JsonElement>(path + "/comments");
        Assert.Equal(0, page.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task File_count_size_and_content_boundaries_follow_the_contract()
    {
        using var ana = await api.Login();
        var path = PathOf(await Open(ana)) + "/comments";
        using var none = Form(null);
        await ProblemAssert.ReadAsync(await ana.PostAsync(path, none), HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        using var many = Form(null, Png, Png, Png, Png);
        await ProblemAssert.ReadAsync(await ana.PostAsync(path, many), HttpStatusCode.BadRequest, "FILE_COUNT_EXCEEDED");
        using var large = Form(null, Pdf(5_000_001));
        await ProblemAssert.ReadAsync(await ana.PostAsync(path, large),
            HttpStatusCode.RequestEntityTooLarge, "FILE_TOO_LARGE");
        foreach (var text in new[] { "", "   ", new string('a', 4001) })
            await ProblemAssert.ReadAsync(await ana.PostAsJsonAsync(path, new { content = text }),
                HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        await ProblemAssert.ReadAsync(await ana.PostAsync(path, new StringContent("text")),
            HttpStatusCode.UnsupportedMediaType, "UNSUPPORTED_MEDIA_TYPE");
        var accepted = await ana.PostAsJsonAsync(path, new { content = new string('a', 4000) });
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        var pdf = Pdf(5_000_000);
        using var exact = Form(null, pdf, pdf, pdf);
        var result = await Created(ana, path, exact);
        var items = result.GetProperty("attachments").EnumerateArray().ToArray();
        Assert.Equal(3, items.Length);
        Assert.All(items, a => Assert.Equal(5_000_000, a.GetProperty("sizeBytes").GetInt64()));
    }

    [Fact]
    public async Task Reads_respect_visibility_and_attachment_ids_cannot_cross_protocols()
    {
        using var ana = await api.Login();
        using var other = await api.Login("bruno");
        using var tech = await api.Login("carlos");
        using var admin = await api.Login("marina");
        using var anonymous = api.Client();
        var first = await Open(ana);
        var path = PathOf(first);
        var second = PathOf(await Open(ana));
        using var upload = Form(null, Png);
        var comment = await Created(ana, path + "/comments", upload);
        var id = comment.GetProperty("attachments")[0].GetProperty("id").GetInt64();
        foreach (var suffix in new[] { "/comments", "/attachments", "/attachments/" + id })
        {
            await ProblemAssert.ReadAsync(await other.GetAsync(path + suffix), HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path + suffix)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(path + suffix)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await tech.GetAsync(path + suffix)).StatusCode);
        }
        await ProblemAssert.ReadAsync(await ana.GetAsync(second + "/attachments/" + id),
            HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
        await ProblemAssert.ReadAsync(await other.PostAsJsonAsync(path + "/comments", new { content = "Texto" }),
            HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
        foreach (var client in new[] { tech, admin })
            await ProblemAssert.ReadAsync(await client.PostAsJsonAsync(path + "/comments", new { content = "Texto" }),
                HttpStatusCode.Forbidden, "FORBIDDEN");
        foreach (var suffix in new[] { "/comments", "/attachments" })
        {
            await ProblemAssert.ReadAsync(await ana.GetAsync(path + suffix + "?pageSize=101"),
                HttpStatusCode.BadRequest, "VALIDATION_ERROR");
            var beyond = await ana.GetFromJsonAsync<JsonElement>(path + suffix + "?page=2");
            Assert.Empty(beyond.GetProperty("items").EnumerateArray());
            Assert.Equal(1, beyond.GetProperty("totalCount").GetInt32());
        }
        var cancelled = await ana.PostAsJsonAsync(path + "/cancel", new { rowVersion = Version(first), reason = "Fim" });
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        await ProblemAssert.ReadAsync(await ana.PostAsJsonAsync(path + "/comments", new { content = "Texto" }),
            HttpStatusCode.Conflict, "INVALID_TICKET_STATE");
        Assert.Equal(Png.Bytes, await ana.GetByteArrayAsync(path + "/attachments/" + id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_reply_is_serialized_with_transfer_or_resolution(bool transfer)
    {
        using var ana = await api.Login();
        using var carlos = await api.Login("carlos");
        using var lia = await api.Login("lia");
        using var admin = await api.Login("marina");
        var claimed = await Claim(carlos, await Open(ana));
        var path = PathOf(claimed);
        var rowVersion = Version(claimed);
        var assigneeId = (await lia.GetFromJsonAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetInt64();
        var reply = new { content = "Resposta" };
        var responses = await Task.WhenAll(carlos.PostAsJsonAsync(path + "/comments", reply),
            transfer ? admin.PostAsJsonAsync(path + "/transfer", new { rowVersion, assigneeId, reason = "Turno" })
                     : carlos.PostAsJsonAsync(path + "/resolve", new { rowVersion, resolution = "Resolvido" }));
        Assert.Equal(HttpStatusCode.OK, responses[1].StatusCode);
        var denied = transfer ? HttpStatusCode.Forbidden : HttpStatusCode.Conflict;
        var success = responses[0].StatusCode == HttpStatusCode.Created;
        if (!success) Assert.Equal(denied, responses[0].StatusCode);
        using var form = Form(null, Png);
        Assert.Equal(denied, (await carlos.PostAsync(path + "/comments", form)).StatusCode);
        var history = await ana.GetFromJsonAsync<JsonElement>(path + "/history");
        var events = history.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(success ? 4 : 3, events.Length);
        Assert.Equal(transfer ? "Transferred" : "Resolved", events[^1].GetProperty("action").GetString());
        Assert.Equal(Enumerable.Range(1, events.Length), events.Select(e => e.GetProperty("sequenceNumber").GetInt32()));
        if (success) Assert.Equal("Commented", events[2].GetProperty("action").GetString());
        if (!transfer)
        {
            Assert.Equal(HttpStatusCode.Conflict, (await ana.PostAsJsonAsync(path + "/comments", reply)).StatusCode);
            var updated = await responses[1].Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(HttpStatusCode.OK, (await ana.PostAsJsonAsync(path + "/confirm",
                new { rowVersion = Version(updated) })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await ana.PostAsJsonAsync(path + "/comments", reply)).StatusCode);
        }
    }

    [Fact]
    public async Task Sql_failure_rolls_back_comment_events_and_private_files()
    {
        using var ana = await api.Login();
        var path = PathOf(await Open(ana));
        var files = Directory.GetFiles(api.StoragePath).Order().ToArray();
        await api.WithDb(async db =>
        {
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE TicketAttachments WITH NOCHECK ADD CONSTRAINT RejectUpload CHECK (OriginalFileName <> 'fail.png')");
            try
            {
                using var form = Form(null, Pdf(), Png with { Name = "fail.png" });
                await ProblemAssert.ReadAsync(await ana.PostAsync(path + "/comments", form),
                    HttpStatusCode.InternalServerError, "INTERNAL_ERROR");
                var comments = await ana.GetFromJsonAsync<JsonElement>(path + "/comments");
                Assert.Equal(0, comments.GetProperty("totalCount").GetInt32());
                var history = await ana.GetFromJsonAsync<JsonElement>(path + "/history");
                Assert.Equal(1, history.GetProperty("totalCount").GetInt32());
                Assert.Equal(files, Directory.GetFiles(api.StoragePath).Order().ToArray());
            }
            finally
            {
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE TicketAttachments DROP CONSTRAINT RejectUpload");
            }
        });
    }

    [Fact]
    public async Task Recovery_preserves_referenced_and_in_flight_uploads_and_cleans_abandoned_files()
    {
        using var ana = await api.Login();
        var path = PathOf(await Open(ana));
        using var form = Form(null, Png);
        var comment = await Created(ana, path + "/comments", form);
        var id = comment.GetProperty("attachments")[0].GetProperty("id").GetInt64();
        var storage = api.Services.GetRequiredService<AttachmentStorage>();
        await api.WithDb(async db =>
        {
            var key = (await db.TicketAttachments.SingleAsync(a => a.Id == id)).StorageKey;
            var committed = Path.Combine(api.StoragePath, key);
            var orphan = Path.Combine(api.StoragePath, Guid.NewGuid().ToString("N"));
            await File.WriteAllBytesAsync(committed + ".pending", []);
            await File.WriteAllBytesAsync(orphan + ".pending", []);
            await File.WriteAllBytesAsync(orphan, Png.Bytes);
            var user = await db.Users.FirstAsync();
            using var batch = await storage.PrepareAsync([new Upload(Png.Name, Png.Type, Png.Bytes)], user, default);
            var live = Path.Combine(api.StoragePath, Assert.Single(batch.Items).StorageKey);
            await storage.RecoverAsync(db, default);
            Assert.False(File.Exists(orphan));
            Assert.False(File.Exists(orphan + ".pending"));
            Assert.False(File.Exists(committed + ".pending"));
            Assert.True(File.Exists(live));
            Assert.True(File.Exists(live + ".pending"));
            Assert.Equal(Png.Bytes, await ana.GetByteArrayAsync(path + "/attachments/" + id));
        });
    }

    [Fact]
    public async Task Unavailable_storage_never_creates_a_ticket()
    {
        var blocked = Path.Combine(api.StoragePath, "not-a-directory");
        await File.WriteAllTextAsync(blocked, "test");
        try
        {
            var logger = api.Services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AttachmentStorage>>();
            await api.WithDb(async db =>
            {
                var store = new TicketStore(db, new AttachmentStorage(blocked, logger));
                var user = await db.Users.FirstAsync(u => u.Role == Role.Requester);
                var category = await db.Categories.FirstAsync(c => c.IsActive);
                var before = await db.Tickets.CountAsync();
                await Assert.ThrowsAnyAsync<IOException>(() => store.OpenAsync(user, category.Id, "Rede", "Falha",
                    [new Upload(Png.Name, Png.Type, Png.Bytes)], null, default));
                Assert.Equal(before, await db.Tickets.CountAsync());
            });
        }
        finally { File.Delete(blocked); }
    }

    [Fact]
    public async Task Jpeg_on_a_single_character_comment_is_only_downloadable_through_the_ticket()
    {
        using var ana = await api.Login();
        using var anonymous = api.Client();
        var ticket = await Open(ana);
        var path = PathOf(ticket);
        var jpeg = Convert.FromBase64String(
            "/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQERMU" +
            "FRUVDA8XGBYUGBIUFRT/2wBDAQMEBAUEBQkFBQkUDQsNFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQU" +
            "FBQUFBQUFBT/wAARCAABAAEDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUF" +
            "BAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVW" +
            "V1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi" +
            "4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAEC" +
            "AxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVm" +
            "Z2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq" +
            "8vP09fb3+Pn6/9oADAMBAAIRAxEAPwD8qqKKKAP/2Q==");
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("A"), "content");
        var file = new ByteArrayContent(jpeg);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "files", "evidencia.jpeg");
        var comment = await Created(ana, path + "/comments", form);
        Assert.Equal("A", comment.GetProperty("content").GetString());
        var item = Assert.Single(comment.GetProperty("attachments").EnumerateArray());
        var id = item.GetProperty("id").GetInt64();
        var route = path + "/attachments/" + id;
        Assert.Equal("image/jpeg", item.GetProperty("contentType").GetString());
        Assert.Equal(jpeg, await ana.GetByteArrayAsync(route));
        await ProblemAssert.ReadAsync(await anonymous.GetAsync(route), HttpStatusCode.Unauthorized, "INVALID_TOKEN");
        await api.WithDb(async db =>
        {
            var saved = await db.TicketAttachments.SingleAsync(a => a.Id == id);
            Assert.True(File.Exists(Path.Combine(api.StoragePath, saved.StorageKey)));
            var direct = "/.supportflow-files/" + saved.StorageKey;
            Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync(direct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await ana.GetAsync(direct)).StatusCode);
        });
        Assert.Equal(Version(ticket), Version(await ana.GetFromJsonAsync<JsonElement>(path)));
    }
}
