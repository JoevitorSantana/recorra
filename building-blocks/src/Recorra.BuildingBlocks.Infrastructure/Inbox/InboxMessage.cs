namespace Recorra.BuildingBlocks.Infrastructure.Inbox;

/// <summary>Registro de que um consumidor JÁ processou um evento.</summary>
public sealed class InboxMessage
{
    public required string Consumer { get; init; }

    public required Guid EventId { get; init; }

    public required string EventType { get; init; }

    public required DateTimeOffset ReceivedAt { get; init; }
}