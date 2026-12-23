using SupportFlow.Core;

namespace SupportFlow.UnitTests;

public class TicketOpeningTests
{
    private static readonly Upload Photo = new("a.png", "image/png", [1, 2]);

    [Fact]
    public void Same_content_always_has_the_same_hash() =>
        Assert.Equal(Hash(1, "Rede", "Falha", Photo), Hash(1, "Rede", "Falha", new Upload("a.png", "image/png", [1, 2])));

    [Fact]
    public void Any_difference_changes_the_hash()
    {
        byte[][] hashes =
        [
            Hash(1, "Rede", "Falha", Photo), Hash(2, "Rede", "Falha", Photo), Hash(1, "RedeF", "alha", Photo),
            Hash(1, "Rede", "Falha"), Hash(1, "Rede", "Falha", Photo, Photo),
            Hash(1, "Rede", "Falha", Photo with { Name = "b.png" }),
            Hash(1, "Rede", "Falha", Photo with { ContentType = "image/jpeg" }),
            Hash(1, "Rede", "Falha", Photo with { Bytes = [1, 3] })
        ];

        Assert.Equal(hashes.Length, hashes.Select(Convert.ToHexString).Distinct().Count());
    }

    private static byte[] Hash(int categoryId, string title, string description, params Upload[] files) =>
        TicketOpening.HashContent(categoryId, title, description, files);
}
