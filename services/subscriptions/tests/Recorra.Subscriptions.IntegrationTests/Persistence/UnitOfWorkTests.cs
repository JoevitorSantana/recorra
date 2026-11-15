using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.Infra.Data.Persistence;
using Recorra.Subscriptions.Infra.Data.Persistence.Configurations;
using Recorra.Subscriptions.Infra.Data.Repositories;
using Recorra.Subscriptions.IntegrationTests.Infrastructure;

namespace Recorra.Subscriptions.IntegrationTests.Persistence;

[Collection(nameof(PostgresCollection))]
public class UnitOfWorkTests(PostgresFixture fixture) : DatabaseTestBase(fixture)
{
    private const string SameDocument = "529.982.247-25";

    [Fact(DisplayName = nameof(DuplicateDocument_SameTenant_ShouldThrowUniqueViolation))]
    [Trait("Integration", "UnitOfWork")]
    public async Task DuplicateDocument_SameTenant_ShouldThrowUniqueViolation()
    {
        await SeedAsync(TestData.NewCustomer(Tenant, document: SameDocument));

        await using var dbContext = NewDbContext();
        await new CustomerRepository(dbContext).AddAsync(
            TestData.NewCustomer(Tenant, document: SameDocument), CancellationToken.None);

        var exception = await Should.ThrowAsync<UniqueConstraintViolationException>(
            () => new UnitOfWork(dbContext, Mapper).CommitAsync(CancellationToken.None));

        exception.ConstraintName.ShouldBe(CustomerConfiguration.UniqueDocumentIndex);
    }

    [Fact(DisplayName = nameof(DuplicateDocument_DifferentTenants_ShouldBeAllowed))]
    [Trait("Integration", "UnitOfWork")]
    public async Task DuplicateDocument_DifferentTenants_ShouldBeAllowed()
    {
        await SeedAsync(TestData.NewCustomer(Tenant, document: SameDocument));

        await using var dbContext = NewDbContext();
        await new CustomerRepository(dbContext).AddAsync(
            TestData.NewCustomer(TenantId.New(), document: SameDocument), CancellationToken.None);

        await Should.NotThrowAsync(() => new UnitOfWork(dbContext, Mapper).CommitAsync(CancellationToken.None));
    }

    [Fact(DisplayName = nameof(ConcurrentUpdates_ShouldDetectLostUpdate))]
    [Trait("Integration", "UnitOfWork")]
    public async Task ConcurrentUpdates_ShouldDetectLostUpdate()
    {
        var plan = TestData.NewPlan(Tenant);
        var customer = TestData.NewCustomer(Tenant);
        var subscription = Subscription.Create(customer, plan, new DateOnly(2026, 11, 1), TestData.Now);
        await SeedAsync(plan, customer, subscription);

        // Duas "requisições" carregam a MESMA versão da assinatura.
        await using var firstContext = NewDbContext();
        await using var secondContext = NewDbContext();
        var first = await new SubscriptionRepository(firstContext).GetByIdAsync(Tenant, subscription.Id, CancellationToken.None);
        var second = await new SubscriptionRepository(secondContext).GetByIdAsync(Tenant, subscription.Id, CancellationToken.None);

        // A primeira cancela e grava.
        first!.Cancel("Cliente pediu", TestData.Now);
        await new UnitOfWork(firstContext, Mapper).CommitAsync(CancellationToken.None);

        // A segunda, com a versão antiga em mãos, tenta marcar como inadimplente.
        second!.MarkPastDue(0, TestData.Now);

        await Should.ThrowAsync<ConcurrencyConflictException>(
            () => new UnitOfWork(secondContext, Mapper).CommitAsync(CancellationToken.None));

        // E o cancelamento sobreviveu.
        await using var readContext = NewDbContext();
        var final = await new SubscriptionRepository(readContext).GetByIdAsync(Tenant, subscription.Id, CancellationToken.None);
        final!.Status.ShouldBe(SubscriptionStatus.Canceled);
    }
}