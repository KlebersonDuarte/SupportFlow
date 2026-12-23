namespace SupportFlow.Core;

public sealed record TicketChange(TicketAction Action, byte[] RowVersion, string? Reason = null,
    long? AssigneeId = null, int? CategoryId = null, Priority? Priority = null, string? Resolution = null);

public enum ChangeError
{
    NotFound, Forbidden, InvalidState, StaleVersion, InvalidAssignee, InvalidCategory, InvalidInput, KeyReused
}

public sealed record ChangeResult(Ticket? Ticket, ChangeError? Error, bool Repeated = false)
{
    public static ChangeResult Rejected(ChangeError error) => new(null, error);
}

public sealed partial class Ticket
{
    public ChangeError? Apply(User actor, TicketChange change, User? target, Category? category,
        int sequence, DateTime now)
    {
        var action = change.Action;
        if (!actor.IsActive || !CanPerform(actor, action)) return ChangeError.Forbidden;
        if (!RowVersion.SequenceEqual(change.RowVersion)) return ChangeError.StaleVersion;
        if (Status != RequiredStatus(action)) return ChangeError.InvalidState;

        TicketSolution? solution = null;
        var reason = change.Reason?.Trim();
        if (action is TicketAction.Transferred or TicketAction.ReturnedToQueue or TicketAction.PriorityChanged
            or TicketAction.Reopened or TicketAction.Cancelled or TicketAction.AdministrativelyClosed
            && (string.IsNullOrEmpty(reason) || change.Reason!.Length > 1000))
            return ChangeError.InvalidInput;

        var oldAssignee = AssigneeId;
        var oldStatus = Status;
        var oldCategory = Category;
        var oldPriority = Priority;
        switch (action)
        {
            case TicketAction.Claimed:
                SetStatus(TicketStatus.InProgress, actor);
                break;
            case TicketAction.Assigned:
            case TicketAction.Transferred:
                if (target is not { IsActive: true, Role: Role.Technician }
                    || target.Id != change.AssigneeId || target.Id == AssigneeId)
                    return ChangeError.InvalidAssignee;
                SetStatus(TicketStatus.InProgress, target);
                break;
            case TicketAction.ReturnedToQueue:
                SetStatus(TicketStatus.Open);
                break;
            case TicketAction.Resolved:
                if (string.IsNullOrWhiteSpace(change.Resolution) || change.Resolution.Length > TicketSolution.MaxLength)
                    return ChangeError.InvalidInput;
                solution = new TicketSolution { Content = change.Resolution.Trim() };
                SetStatus(TicketStatus.Resolved);
                break;
            case TicketAction.Reopened:
                if (target is null) return ChangeError.InvalidState;
                if (target is { IsActive: true, Role: Role.Technician })
                    SetStatus(TicketStatus.InProgress, target);
                else
                    SetStatus(TicketStatus.Open);
                break;
            case TicketAction.AdministrativelyClosed:
            case TicketAction.Confirmed:
                if (action == TicketAction.AdministrativelyClosed && Requester.IsActive)
                    return ChangeError.InvalidState;
                SetStatus(TicketStatus.Closed);
                ClosedAt = now;
                break;
            case TicketAction.Cancelled:
                SetStatus(TicketStatus.Cancelled);
                break;
            case TicketAction.CategoryChanged:
                if (category is not { IsActive: true } || category.Id != change.CategoryId)
                    return ChangeError.InvalidCategory;
                if (category.Id == CategoryId) return ChangeError.InvalidState;
                Category = category;
                CategoryId = category.Id;
                break;
            case TicketAction.PriorityChanged:
                if (change.Priority is not (Priority.Normal or Priority.High)) return ChangeError.InvalidInput;
                if (Priority == change.Priority) return ChangeError.InvalidState;
                Priority = change.Priority.Value;
                break;
            default:
                return ChangeError.InvalidInput;
        }

        UpdatedAt = now;
        History.Add(new TicketEvent
        {
            SequenceNumber = sequence, Action = action, ActorId = actor.Id, CreatedAt = now,
            Reason = reason, Solution = solution, FromStatus = oldStatus, ToStatus = Status,
            FromAssigneeId = oldAssignee, ToAssigneeId = AssigneeId,
            FromCategoryId = oldCategory.Id, FromCategoryName = oldCategory.Name,
            ToCategoryId = Category.Id, ToCategoryName = Category.Name,
            FromPriority = oldPriority, ToPriority = Priority
        });
        return null;
    }

    private bool CanPerform(User actor, TicketAction action) => action switch
    {
        TicketAction.Cancelled or TicketAction.Confirmed or TicketAction.Reopened =>
            actor.Role == Role.Requester && actor.Id == RequesterId,
        TicketAction.Assigned or TicketAction.Transferred or TicketAction.AdministrativelyClosed =>
            actor.Role == Role.Admin,
        TicketAction.Claimed => actor.Role == Role.Technician,
        TicketAction.Resolved or TicketAction.ReturnedToQueue or TicketAction.CategoryChanged
            or TicketAction.PriorityChanged => actor.Role == Role.Technician
                && (Status != TicketStatus.InProgress || AssigneeId == actor.Id),
        _ => false
    };

    private static TicketStatus RequiredStatus(TicketAction action) => action switch
    {
        TicketAction.Claimed or TicketAction.Assigned or TicketAction.Cancelled => TicketStatus.Open,
        TicketAction.Confirmed or TicketAction.Reopened or TicketAction.AdministrativelyClosed => TicketStatus.Resolved,
        _ => TicketStatus.InProgress
    };

    private void SetStatus(TicketStatus status, User? owner = null)
    {
        Assignee = owner;
        AssigneeId = owner?.Id;
        Status = status;
    }
}
