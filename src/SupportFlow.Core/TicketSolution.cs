namespace SupportFlow.Core;

public sealed class TicketSolution
{
    public const int MaxLength = 4000;

    public long Id { get; init; }
    public long TicketId { get; init; }
    public long HistoryId { get; init; }
    public TicketEvent History { get; init; } = null!;
    public required string Content { get; init; }
}
