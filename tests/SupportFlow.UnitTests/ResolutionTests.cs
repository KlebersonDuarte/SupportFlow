using SupportFlow.Core;

namespace SupportFlow.UnitTests;

public class ResolutionTests
{
    private static User Account(long id, Role role) =>
        new() { Id = id, Role = role, FullName = $"User {id}", Email = $"{id}@example.com" };

    private readonly User technician = Account(2, Role.Technician);
    private readonly User admin = Account(3, Role.Admin);
    private readonly Ticket ticket = Ticket.Open(Account(1, Role.Requester), new Category { Id = 1, Name = "Rede" },
        "Falha", "Sem conexão", DateTime.UtcNow);

    private ChangeError? Apply(User actor, TicketChange change, User? target = null) =>
        ticket.Apply(actor, change, target, null, ticket.History.Count + 1, DateTime.UtcNow);

    private void Resolve()
    {
        Assert.Null(Apply(technician, new(TicketAction.Claimed, [])));
        Assert.Null(Apply(technician, new(TicketAction.Resolved, [], Resolution: "  Cabo substituído  ")));
        Assert.Equal(TicketStatus.Resolved, ticket.Status);
        Assert.Null(ticket.AssigneeId);
        Assert.Null(ticket.ClosedAt);
        var last = ticket.History.Last();
        Assert.Equal("Cabo substituído", last.Solution!.Content);
        Assert.Equal(technician.Id, last.FromAssigneeId);
        Assert.Null(last.ToAssigneeId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Only_the_requester_can_reopen_and_the_last_author_must_be_active_to_resume(bool active)
    {
        Resolve();
        technician.IsActive = active;
        var reopen = new TicketChange(TicketAction.Reopened, [], "Falha recorrente");
        Assert.Equal(ChangeError.Forbidden, Apply(Account(4, Role.Requester), reopen, technician));
        Assert.Equal(ChangeError.Forbidden, Apply(admin, reopen, technician));
        Assert.Null(Apply(ticket.Requester, reopen, technician));
        Assert.Equal(active ? TicketStatus.InProgress : TicketStatus.Open, ticket.Status);
        Assert.Equal(active ? technician.Id : (long?)null, ticket.AssigneeId);
        Assert.Equal(4, ticket.History.Count);
        Assert.Single(ticket.History, e => e.Solution != null);
    }

    [Fact]
    public void Administrative_closure_needs_an_inactive_requester_and_a_reason()
    {
        Resolve();
        var close = new TicketChange(TicketAction.AdministrativelyClosed, [], "Conta desativada");
        Assert.Equal(ChangeError.InvalidState, Apply(admin, close));
        ticket.Requester.IsActive = false;
        Assert.Equal(ChangeError.InvalidInput, Apply(admin, close with { Reason = " " }));
        Assert.Equal(ChangeError.Forbidden, Apply(ticket.Requester, new(TicketAction.Confirmed, [])));
        Assert.Null(Apply(admin, close));
        Assert.Equal(TicketStatus.Closed, ticket.Status);
        Assert.Equal(ticket.History.Last().CreatedAt, ticket.ClosedAt);
        Assert.Equal(4, ticket.History.Count);
    }

    [Fact]
    public void Invalid_resolution_cannot_change_the_ticket_or_history()
    {
        Assert.Null(Apply(technician, new(TicketAction.Claimed, [])));
        foreach (var text in new[] { null, " ", new string('x', 4001) })
            Assert.Equal(ChangeError.InvalidInput, Apply(technician, new(TicketAction.Resolved, [], Resolution: text)));
        Assert.Equal(technician.Id, ticket.AssigneeId);
        Assert.Equal(2, ticket.History.Count);
        Assert.Equal(TicketStatus.InProgress, ticket.Status);
    }
}
