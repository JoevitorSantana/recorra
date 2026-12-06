using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.Infrastructure.Persistence;

/// <summary>
/// Executa um comando num scope novo, dentro de uma transação explícita:
/// a reserva de linhas (FOR UPDATE), o caso de uso e o Outbox são confirmados juntos.
/// </summary>
public sealed class TransactionalCommandRunner<TDbContext>(IServiceScopeFactory scopeFactory)
    where TDbContext : DbContext
{
    public async Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken)
        where TResponse : Result, IResultFactory<TResponse>
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        var response = await sender.Send(request, cancellationToken);

        // Falha (Result) ou exceção: sem commit. O 'await using' desfaz a transação e solta os locks.
        if (response.IsSuccess)
            await transaction.CommitAsync(cancellationToken);

        return response;
    }
}