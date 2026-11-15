using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.Contracts;

namespace Recorra.BuildingBlocks.Application.IntegrationEvents;

/// <summary>Um evento de integração e para onde ele vai.</summary>
public sealed record OutgoingIntegrationEvent(string Topic, string Key, IIntegrationEvent Event);

/// <summary>
/// Fronteira entre o modelo interno e o contrato público: decide QUAIS eventos de
/// domínio saem do serviço e COMO eles aparecem lá fora.
/// </summary>
public interface IIntegrationEventMapper
{
    IEnumerable<OutgoingIntegrationEvent> Map(IAggregateRoot aggregate, IDomainEvent domainEvent);
}

/// <summary>Reage a um evento de integração vindo de outro serviço.</summary>
public interface IIntegrationEventHandler<TEvent>
    where TEvent : IIntegrationEvent
{
    Task<Result> Handle(TEvent integrationEvent, CancellationToken cancellationToken);
}