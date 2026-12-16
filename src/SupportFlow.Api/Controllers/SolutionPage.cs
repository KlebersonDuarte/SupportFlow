using SupportFlow.Core;

namespace SupportFlow.Api.Controllers;

public sealed record SolutionPage(SolutionItem[] Items, int Page, int PageSize, int TotalCount, int TotalPages);

public sealed record SolutionItem(int SequenceNumber, Person Author, string Resolution, DateTime CreatedAt)
{
    public static SolutionItem From(TicketSolution solution)
    {
        var history = solution.History;
        return new SolutionItem(history.SequenceNumber, new Person(history.ActorId, history.Actor.FullName),
            solution.Content, DateTime.SpecifyKind(history.CreatedAt, DateTimeKind.Utc));
    }
}
