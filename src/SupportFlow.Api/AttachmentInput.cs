using System.Buffers.Binary;
using Microsoft.AspNetCore.Mvc;
using SupportFlow.Core;

namespace SupportFlow.Api;

internal static class AttachmentInput
{
    public const int MaxBytes = 5_000_000;
    public const int MaxCount = 3;

    public static async Task<(IReadOnlyList<Upload> Files, ObjectResult? Error)> ReadAsync(
        HttpContext context, CancellationToken ct)
    {
        var form = await context.Request.ReadFormAsync(ct);
        if (form.Files.Count > MaxCount)
            return ([], ApiErrors.Result(context, 400, "FILE_COUNT_EXCEEDED", "Envie até três arquivos por vez."));
        if (form.Files.Count == 0 || form.Files.Any(f => !f.Name.Equals("files", StringComparison.OrdinalIgnoreCase)))
            return ([], ApiErrors.Result(context, 400, "VALIDATION_ERROR", "Informe os arquivos no campo files."));
        if (form.Files.Any(f => f.Length > MaxBytes))
            return ([], ApiErrors.Result(context, 413, "FILE_TOO_LARGE", "Cada arquivo deve ter até 5 MB."));

        var uploads = new List<Upload>();
        foreach (var file in form.Files)
        {
            var name = file.FileName.Replace('\\', '/').Split('/')[^1].Trim();
            var type = Path.GetExtension(name).ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".pdf" => "application/pdf",
                _ => null
            };
            if (name.Length is 0 or > 255 || name.Any(char.IsControl) || type is null ||
                !type.Equals(file.ContentType, StringComparison.OrdinalIgnoreCase) || file.Length == 0)
                return ([], Invalid(context));

            var bytes = new byte[(int)file.Length];
            await using var source = file.OpenReadStream();
            await source.ReadExactlyAsync(bytes, ct);
            if (!MatchesFormat(bytes, type)) return ([], Invalid(context));
            uploads.Add(new Upload(name, type, bytes));
        }
        return (uploads, null);
    }

    private static ObjectResult Invalid(HttpContext context) =>
        ApiErrors.Result(context, 422, "INVALID_FILE", "Envie um arquivo PNG, JPEG ou PDF válido e não vazio.");

    private static bool MatchesFormat(ReadOnlySpan<byte> data, string type) => type switch
    {
        "image/png" => IsPng(data),
        "image/jpeg" => IsJpeg(data),
        "application/pdf" => data.StartsWith("%PDF-"u8) && data.IndexOf(" obj"u8) >= 0
            && data.IndexOf("endobj"u8) >= 0 && data.IndexOf("startxref"u8) >= 0
            && data[^Math.Min(1024, data.Length)..].IndexOf("%%EOF"u8) >= 0,
        _ => false
    };

    private static bool IsPng(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (!data.StartsWith(signature) || data.Length < 33 || !data[12..].StartsWith("IHDR"u8)
            || BinaryPrimitives.ReadUInt32BigEndian(data[8..]) != 13) return false;
        var hasPixels = false;
        for (var offset = 33; offset <= data.Length - 12;)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
            if (length > data.Length - offset - 12) return false;
            var chunk = data.Slice(offset + 4, 4);
            if (chunk.SequenceEqual("IDAT"u8) && length > 0) hasPixels = true;
            if (chunk.SequenceEqual("IEND"u8)) return hasPixels && length == 0 && offset + 12 == data.Length;
            offset += 12 + (int)length;
        }
        return false;
    }

    private static bool IsJpeg(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12 || data[0] != 0xff || data[1] != 0xd8 ||
            data[^2] != 0xff || data[^1] != 0xd9) return false;
        var frame = false;
        for (var offset = 2; offset < data.Length - 4;)
        {
            if (data[offset++] != 0xff) return false;
            while (offset < data.Length - 3 && data[offset] == 0xff) offset++;
            var marker = data[offset++];
            var length = BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
            if (length < 2 || length > data.Length - offset - 2) return false;
            if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc)) frame = true;
            if (marker == 0xda) return frame && length < data.Length - offset - 2;
            offset += length;
        }
        return false;
    }
}
