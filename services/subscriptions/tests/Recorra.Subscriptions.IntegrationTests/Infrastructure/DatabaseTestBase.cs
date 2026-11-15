using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Application.IntegrationEvents;
using Recorra.Subscriptions.Infra.Data.Persistence;

namespace Recorra.Subscriptions.IntegrationTests.Infrastructure;

public abstract class DatabaseTestBase(PostgresFixture fixture)
{
    /// <summary>Um tenant novo por teste: isolamento sem limpar tabelas.</summary>
    protected TenantId Tenant { get; } = TenantId.New();

    protected SubscriptionsDbContext NewDbContext() => fixture.CreateDbContext();

    /// <summary>O mesmo mapeador da aplicação: os testes também gravam o Outbox.</summary>
    protected static readonly IIntegrationEventMapper Mapper = new SubscriptionsIntegrationEventMapper();

    /// <summary>Grava entidades em um DbContext próprio, como se fosse outra requisição.</summary>
    protected async Task SeedAsync(params object[] entities)
    {
        await using var dbContext = NewDbContext();
        dbContext.AddRange(entities);
        await dbContext.SaveChangesAsync();
    }
}