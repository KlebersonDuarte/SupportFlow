using SupportFlow.Core;
namespace SupportFlow.UnitTests;

public class ProtocolTests
{
    [Theory]
    [InlineData(42, "SF-000042")]
    [InlineData(1234567, "SF-1234567")]
    public void Round_trips_canonical_protocols(long id, string protocol)
    {
        Assert.Equal(protocol, TicketProtocol.Format(id));
        Assert.True(TicketProtocol.TryParse(protocol, out var parsed));
        Assert.Equal(id, parsed);
    }

    [Theory]
    [InlineData("SF-000000")]
    [InlineData("SF-42")]
    [InlineData("SF-0000042")]
    [InlineData("SF-9223372036854775808")]
    [InlineData("42")]
    public void Rejects_noncanonical_protocols(string value) =>
        Assert.False(TicketProtocol.TryParse(value, out _));
}
