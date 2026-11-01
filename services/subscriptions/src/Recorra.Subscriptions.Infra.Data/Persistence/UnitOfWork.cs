using Microsoft.EntityFrameworkCore;
using Npgsql;
using Recorra.BuildingBlocks.Application.Abstractions;

namespace Recorra.Subscriptions.Infra.Data.Persistence;

internal sealed class UnitOfWork(SubscriptionsDbContext dbContext) : IUnitOfWork
{
    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Na Parte 5, os eventos de domínio serão gravados no Outbox AQUI,
            // na mesma transação deste SaveChanges.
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
    }
}