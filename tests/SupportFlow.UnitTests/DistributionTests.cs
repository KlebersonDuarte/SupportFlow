using SupportFlow.Core;

namespace SupportFlow.UnitTests;

public class DistributionTests
{
    private static User Account(long id, Role role) =>
        new() { Id = id, Role = role, FullName = $"User {id}", Email = $"{id}@example.com" };

    private readonly User admin = Account(1, Role.Admin);
    private readonly User tech = Account(2, Role.Technician);
    private readonly User other = Account(3, Role.Technician);
    private readonly Ticket ticket = Ticket.Open(Account(4, Role.Requester), new Category { Id = 1, Name = "Rede" },
        "Falha", "Sem conexão", DateTime.UtcNow);

    private ChangeError? Apply(User actor, TicketChange change, User? target = null, Category? category = null) =>
        ticket.Apply(actor, change, target, category, ticket.History.Count + 1, DateTime.UtcNow);

    [Fact]
    public void Transfer_preserves_previous_owner_and_revokes_their_right_to_return()
    {
        Assert.Null(Apply(admin, new(TicketAction.Assigned, [], AssigneeId: tech.Id), tech));
        Assert.Null(Apply(admin, new(TicketAction.Transferred, [], "  Escala  ", other.Id), other));
        var transfer = ticket.History.Last();
        Assert.Equal(admin.Id, transfer.ActorId);
        Assert.Equal(tech.Id, transfer.FromAssigneeId);
        Assert.Equal(other.Id, transfer.ToAssigneeId);
        Assert.Equal("Escala", transfer.Reason);
        Assert.Equal(ChangeError.Forbidden, Apply(tech, new(TicketAction.ReturnedToQueue, [], "Fim")));
        Assert.Equal(3, ticket.History.Count);
        Assert.Equal(other.Id, ticket.AssigneeId);
    }

    [Fact]
    public void Only_active_technicians_can_receive_assignments()
    {
        other.IsActive = false;
        foreach (var target in new[] { admin, other, ticket.Requester })
            Assert.Equal(ChangeError.InvalidAssignee,
                Apply(admin, new(TicketAction.Assigned, [], AssigneeId: target.Id), target));
        Assert.Single(ticket.History);
        Assert.Null(ticket.AssigneeId);
    }

    [Fact]
    public void Changing_classification_records_old_and_new_values_and_return_keeps_them()
    {
        var initial = ticket.CreatedAt;
        Assert.Null(Apply(tech, new(TicketAction.Claimed, [])));
        var category = new Category { Id = 7, Name = "Software" };
        Assert.Null(Apply(tech, new(TicketAction.CategoryChanged, [], CategoryId: 7), category: category));
        Assert.Equal("Rede", ticket.History.Last().FromCategoryName);
        Assert.Equal("Software", ticket.History.Last().ToCategoryName);
        Assert.Null(Apply(tech, new(TicketAction.PriorityChanged, [], "Bloqueio", Priority: Priority.High)));
        Assert.Equal(Priority.Normal, ticket.History.Last().FromPriority);
        Assert.Equal(Priority.High, ticket.History.Last().ToPriority);
        Assert.Null(Apply(tech, new(TicketAction.ReturnedToQueue, [], "Mudança de turno")));
        Assert.Null(ticket.AssigneeId);
        Assert.Equal(TicketStatus.Open, ticket.Status);
        Assert.Equal(initial, ticket.CreatedAt);
        Assert.Equal(Priority.High, ticket.Priority);
        Assert.Equal(7, ticket.CategoryId);
        Assert.Equal(Enumerable.Range(1, 5), ticket.History.Select(e => e.SequenceNumber));
    }

    [Fact]
    public void Invalid_changes_leave_the_ticket_untouched()
    {
        Assert.Equal(ChangeError.Forbidden, Apply(ticket.Requester, new(TicketAction.Claimed, [])));
        Assert.Equal(ChangeError.StaleVersion, Apply(tech, new(TicketAction.Claimed, [1])));
        Assert.Null(Apply(tech, new(TicketAction.Claimed, [])));
        Assert.Equal(ChangeError.InvalidState, Apply(other, new(TicketAction.Claimed, [])));
        Assert.Equal(ChangeError.InvalidInput, Apply(tech, new(TicketAction.ReturnedToQueue, [], " ")));
        Assert.Equal(ChangeError.InvalidInput, Apply(tech, new(TicketAction.PriorityChanged, [], Priority: Priority.High)));
        Assert.Equal(ChangeError.InvalidCategory, Apply(tech, new(TicketAction.CategoryChanged, [], CategoryId: 9)));
        Assert.Equal(tech.Id, ticket.AssigneeId);
        Assert.Equal(Priority.Normal, ticket.Priority);
        Assert.Equal(2, ticket.History.Count);
    }
}
