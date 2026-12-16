using SupportFlow.Core;

namespace SupportFlow.UnitTests;

public class TicketTests
{
    private readonly User requester = new()
    {
        Id = 15, Email = "ana@example.com", FullName = "Ana", Role = Role.Requester
    };
    private readonly Category category = new() { Id = 3, Name = "Rede" };

    [Fact]
    public void Opening_at_field_limits_creates_one_event_with_the_category_snapshot()
    {
        var now = DateTime.UtcNow;
        var ticket = Ticket.Open(requester, category, new string('A', 150), new string('B', 4000), now);
        Assert.Equal(TicketStatus.Open, ticket.Status);
        Assert.Equal(Priority.Normal, ticket.Priority);
        Assert.Null(ticket.AssigneeId);
        var item = Assert.Single(ticket.History);
        Assert.Equal(1, item.SequenceNumber);
        Assert.Equal(TicketAction.Created, item.Action);
        Assert.Equal(requester.Id, item.ActorId);
        Assert.Equal(category.Name, item.ToCategoryName);
        Assert.Equal(now, item.CreatedAt);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(151, 1)]
    [InlineData(1, 4001)]
    public void Rejects_invalid_lengths(int title, int description)
    {
        Assert.ThrowsAny<ArgumentException>(() =>
            Ticket.Open(requester, category, new string('A', title), new string('B', description), DateTime.UtcNow));
    }

    [Fact]
    public void Cannot_open_in_an_inactive_category()
    {
        category.IsActive = false;
        Assert.Throws<InvalidOperationException>(() =>
            Ticket.Open(requester, category, "Rede", "Sem conexão", DateTime.UtcNow));
    }
}
