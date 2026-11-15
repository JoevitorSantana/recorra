using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Domain.SeedWork;

namespace Recorra.BuildingBlocks.Infrastructure.Outbox;

public static class OutboxDbContextExtensions
{
    /// <summary>
    /// Transforma os eventos de domínio dos agregados rastreados em linhas de Outbox,
    /// no MESMO DbContext: o próximo SaveChanges grava tudo junto, em uma transação.
    /// Devolve os agregados, para que os eventos sejam limpos só depois do commit.
    /// </summary>
    public static IReadOnlyList<IAggregateRoot> StageDomainEventsInOutbox(
        this DbContext dbContext, IIntegrationEventMapper mapper)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(mapper);

        var aggregates = dbContext.ChangeTracker
            .Entries<IAggregateRoot>()
            .Select(entry => entry.Entity)
            .Where(aggregate => aggregate.DomainEvents.Count > 0)
            .ToList();

        var outbox = dbContext.Set<OutboxMessage>();

        foreach (var aggregate in aggregates)
            foreach (var domainEvent in aggregate.DomainEvents)
                foreach (var outgoing in mapper.Map(aggregate, domainEvent))
                    outbox.Add(OutboxMessage.From(outgoing));

        return aggregates;
    }
}