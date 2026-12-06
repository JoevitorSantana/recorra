using Microsoft.EntityFrameworkCore;
using Npgsql;
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Infrastructure.Outbox;

namespace Recorra.BuildingBlocks.Infrastructure.Persistence;

/// <summary>
/// O UnitOfWork da Parte 5, genérico no DbContext: Outbox na mesma transação
/// e tradução dos erros do banco para as exceções da Application.
/// </summary>
public sealed class EfUnitOfWork<TDbContext>(TDbContext dbContext, IIntegrationEventMapper integrationEventMapper)
    : IUnitOfWork
    where TDbContext : DbContext
{
    public async Task CommitAsync(CancellationToken cancellationToken)
    {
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

        foreach (var aggregate in aggregates)
            aggregate.ClearDomainEvents();
    }
}