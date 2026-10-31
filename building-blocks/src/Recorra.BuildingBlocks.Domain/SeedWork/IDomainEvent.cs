using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Recorra.BuildingBlocks.Domain.SeedWork;

/// <summary>
/// Fato relevante que aconteceu no domínio (sempre no passado: SubscriptionCanceled).
/// </summary>
public interface IDomainEvent
{
    /// <summary>Identificador único do evento; base da idempotência dos consumidores (Inbox).</summary>
    Guid EventId { get; }

    DateTimeOffset OccurredAt { get; }
}

/// <summary>
/// Base dos eventos de domínio. Records são imutáveis, como todo fato passado deve ser.
/// </summary>
public abstract record DomainEvent(DateTimeOffset OccurredAt) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.CreateVersion7();
}