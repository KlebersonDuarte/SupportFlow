using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SupportFlow.Core;

namespace SupportFlow.Infrastructure;

public sealed class AttachmentStorage(string directory, ILogger<AttachmentStorage> logger)
{
    public Stream Open(string storageKey)
    {
        if (!Guid.TryParseExact(storageKey, "N", out _)) throw new InvalidDataException();
        return File.OpenRead(Path.Combine(directory, storageKey));
    }

    public async Task<UploadBatch> PrepareAsync(IReadOnlyList<Upload> uploads, User actor, CancellationToken ct)
    {
        var batch = new UploadBatch(logger);
        try
        {
            foreach (var upload in uploads)
            {
                Directory.CreateDirectory(directory);
                var key = Guid.NewGuid().ToString("N");
                if (File.Exists(Path.Combine(directory, key))) throw new IOException("Chave de arquivo em uso.");
                await batch.WriteAsync(Path.Combine(directory, key), key, upload, actor, ct);
            }
            return batch;
        }
        catch
        {
            batch.Dispose();
            throw;
        }
    }

    // A locked marker belongs to a live request. Recover only our own interrupted writes.
    public async Task RecoverAsync(SupportFlowDb db, CancellationToken ct)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var marker in Directory.EnumerateFiles(directory, "*.pending"))
        {
            var key = Path.GetFileNameWithoutExtension(marker);
            if (!Guid.TryParseExact(key, "N", out _)) continue;
            try
            {
                using (File.Open(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    if (!await db.TicketAttachments.AnyAsync(a => a.StorageKey == key, ct))
                        File.Delete(Path.Combine(directory, key));
                }
                File.Delete(marker);
            }
            catch (IOException) { logger.LogInformation("Limpeza de anexo adiada."); }
            catch (UnauthorizedAccessException) { logger.LogWarning("Sem permissão para limpar anexo pendente."); }
        }
    }
}

public sealed class UploadBatch(ILogger<AttachmentStorage> logger) : IDisposable
{
    private readonly List<(string Path, FileStream Marker)> pending = [];
    private bool committing;
    private bool committed;
    public List<TicketAttachment> Items { get; } = [];

    internal async Task WriteAsync(string path, string key, Upload upload, User actor, CancellationToken ct)
    {
        var marker = File.Open(path + ".pending", FileMode.CreateNew, FileAccess.Write, FileShare.None);
        pending.Add((path, marker));
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            81920, FileOptions.Asynchronous);
        await file.WriteAsync(upload.Bytes, ct);
        file.Flush(flushToDisk: true);
        Items.Add(new TicketAttachment
        {
            UploadedBy = actor, UploadedById = actor.Id, OriginalFileName = upload.Name, StorageKey = key,
            ContentType = upload.ContentType, SizeBytes = upload.Bytes.Length,
            Sha256Hash = SHA256.HashData(upload.Bytes), CreatedAt = DateTime.UtcNow
        });
    }

    public async Task CommitAsync(SupportFlowDb db, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        ct.ThrowIfCancellationRequested();
        // If SQL loses the connection during COMMIT, only recovery can tell which files to keep.
        committing = true;
        await db.Database.CommitTransactionAsync(CancellationToken.None);
        committed = true;
    }

    public void Dispose()
    {
        foreach (var (path, marker) in pending)
        {
            marker.Dispose();
            if (committing && !committed) continue;
            try
            {
                if (!committed) File.Delete(path);
                File.Delete(path + ".pending");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("Limpeza de anexo adiada para a próxima inicialização.");
            }
        }
    }
}
