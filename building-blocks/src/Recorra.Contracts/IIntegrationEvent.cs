namespace Recorra.Contracts;

/// <summary>
/// Evento publicado para outros serviços. É CONTRATO: mudanças incompatíveis exigem nova versão (V2).
/// </summary>
public interface IIntegrationEvent
{
    /// <summary>Id único; os consumidores o usam para deduplicar (Inbox).</summary>
    Guid EventId { get; }

    DateTimeOffset OccurredAt { get; }

    Guid TenantId { get; }
}