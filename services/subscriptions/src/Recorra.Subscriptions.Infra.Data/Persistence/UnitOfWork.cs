using Microsoft.EntityFrameworkCore;
using Npgsql;
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Infrastructure.Outbox;

namespace Recorra.Subscriptions.Infra.Data.Persistence;

internal sealed class UnitOfWork(SubscriptionsDbContext dbContext, IIntegrationEventMapper integrationEventMapper)
    : IUnitOfWork
{
    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        // Transactional Outbox: os eventos viram linhas na MESMA transação do SaveChanges.
        var aggregates = dbContext.StageDomainEventsInOutbox(integrationEventMapper);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new ConcurrencyConflictException(
                "O registro foi alterado por outra operação. Recarregue e tente novamente.", exception);
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres)
        {
            throw new UniqueConstraintViolationException(postgres.ConstraintName, exception);
        }

        // Só depois do commit: se a gravação falhasse, os eventos não poderiam ter "acontecido".
        foreach (var aggregate in aggregates)
            aggregate.ClearDomainEvents();
    }
}