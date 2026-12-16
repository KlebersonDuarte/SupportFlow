namespace SupportFlow.Core;

public sealed record TicketChange(TicketAction Action, byte[] RowVersion, string? Reason = null,
    long? AssigneeId = null, int? CategoryId = null, Priority? Priority = null);

public enum ChangeError
{
    NotFound, Forbidden, InvalidState, StaleVersion, InvalidAssignee, InvalidCategory, InvalidInput
}

public sealed record ChangeResult(Ticket? Ticket, ChangeError? Error)
{
    public static ChangeResult Rejected(ChangeError error) => new(null, error);
}

public sealed partial class Ticket
{
    public ChangeError? Apply(User actor, TicketChange change, User? target, Category? category,
        int sequence, DateTime now)
    {
        var action = change.Action;
        var fromQueue = action is TicketAction.Claimed or TicketAction.Assigned;
        var administrative = action is TicketAction.Assigned or TicketAction.Transferred;
        if (!actor.IsActive || actor.Role != (administrative ? Role.Admin : Role.Technician))
            return ChangeError.Forbidden;
        if (!administrative && !fromQueue && Status == TicketStatus.InProgress && AssigneeId != actor.Id)
            return ChangeError.Forbidden;
        if (!RowVersion.SequenceEqual(change.RowVersion)) return ChangeError.StaleVersion;
        if (Status != (fromQueue ? TicketStatus.Open : TicketStatus.InProgress))
            return ChangeError.InvalidState;

        var reason = change.Reason?.Trim();
        if (action is TicketAction.Transferred or TicketAction.ReturnedToQueue or TicketAction.PriorityChanged
            && (string.IsNullOrEmpty(reason) || change.Reason!.Length > 1000))
            return ChangeError.InvalidInput;

        var oldAssignee = AssigneeId;
        var oldStatus = Status;
        var oldCategory = Category;
        var oldPriority = Priority;
        switch (action)
        {
            case TicketAction.Claimed:
                SetOwner(actor);
                break;
            case TicketAction.Assigned:
            case TicketAction.Transferred:
                if (target is not { IsActive: true, Role: Role.Technician }
                    || target.Id != change.AssigneeId || target.Id == AssigneeId)
                    return ChangeError.InvalidAssignee;
                SetOwner(target);
                break;
            case TicketAction.ReturnedToQueue:
                SetOwner(null);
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
            Reason = reason, FromStatus = oldStatus, ToStatus = Status,
            FromAssigneeId = oldAssignee, ToAssigneeId = AssigneeId,
            FromCategoryId = oldCategory.Id, FromCategoryName = oldCategory.Name,
            ToCategoryId = Category.Id, ToCategoryName = Category.Name,
            FromPriority = oldPriority, ToPriority = Priority
        });
        return null;
    }

    private void SetOwner(User? owner)
    {
        Assignee = owner;
        AssigneeId = owner?.Id;
        Status = owner is null ? TicketStatus.Open : TicketStatus.InProgress;
    }
}
