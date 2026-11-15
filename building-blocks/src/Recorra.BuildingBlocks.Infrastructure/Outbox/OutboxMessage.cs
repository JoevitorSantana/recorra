using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Messaging.Serialization;

namespace Recorra.BuildingBlocks.Infrastructure.Outbox;

/// <summary>Um evento de integração esperando para ser publicado no Kafka.</summary>
public sealed class OutboxMessage
{
    /// <summary>O próprio EventId: publicar duas vezes gera a mesma mensagem, e o consumidor deduplica.</summary>
    public required Guid Id { get; init; }

    public required string Topic { get; init; }

    public required string MessageKey { get; init; }

    public required string EventType { get; init; }

    public required Guid TenantId { get; init; }

    /// <summary>JSON do evento (jsonb: legível com um SELECT no psql).</summary>
    public required string Payload { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public DateTimeOffset? ProcessedAt { get; set; }

    public int Attempts { get; set; }

    public string? LastError { get; set; }

    public static OutboxMessage From(OutgoingIntegrationEvent outgoing)
    {
        ArgumentNullException.ThrowIfNull(outgoing);

        return new OutboxMessage
        {
            Id = outgoing.Event.EventId,
            Topic = outgoing.Topic,
            MessageKey = outgoing.Key,
            EventType = IntegrationEventSerializer.GetEventTypeName(outgoing.Event.GetType()),
            TenantId = outgoing.Event.TenantId,
            Payload = IntegrationEventSerializer.Serialize(outgoing.Event),
            OccurredAt = outgoing.Event.OccurredAt,
        };
    }
}