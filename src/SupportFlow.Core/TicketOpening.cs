using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace SupportFlow.Core;

public sealed class TicketOpening
{
    public long RequesterId { get; init; }
    public Guid Key { get; init; }
    public required byte[] ContentHash { get; init; }
    public long TicketId { get; init; }
    public required Ticket Ticket { get; init; }

    public static byte[] HashContent(int categoryId, string title, string description, IReadOnlyList<Upload> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendNumber(categoryId);
        AppendText(title);
        AppendText(description);
        foreach (var file in files)
        {
            AppendText(file.Name);
            AppendText(file.ContentType);
            Append(file.Bytes);
        }
        return hash.GetHashAndReset();

        void AppendText(string text) => Append(Encoding.UTF8.GetBytes(text));

        // The length keeps "ab" + "c" different from "a" + "bc".
        void Append(byte[] bytes)
        {
            AppendNumber(bytes.Length);
            hash.AppendData(bytes);
        }

        void AppendNumber(int number)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(bytes, number);
            hash.AppendData(bytes);
        }
    }
}
