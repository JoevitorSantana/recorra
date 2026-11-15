using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.Infra.Data.Persistence;
using Recorra.Subscriptions.Infra.Data.Repositories;
using Recorra.Subscriptions.IntegrationTests.Infrastructure;

namespace Recorra.Subscriptions.IntegrationTests.Persistence;

[Collection(nameof(PostgresCollection))]
public class RepositoryTests(PostgresFixture fixture) : DatabaseTestBase(fixture)
{
    [Fact(DisplayName = nameof(Plan_AddAndCommit_ShouldRoundTripAllFields))]
    [Trait("Integration", "Repository")]
    public async Task Plan_AddAndCommit_ShouldRoundTripAllFields()
    {
        var plan = TestData.NewPlan(Tenant, trialDays: 7);

        await using (var writeContext = NewDbContext())
        {
            await new PlanRepository(writeContext).AddAsync(plan, CancellationToken.None);
            await new UnitOfWork(writeContext, Mapper).CommitAsync(CancellationToken.None);
        }

        await using var readContext = NewDbContext();
        var loaded = await new PlanRepository(readContext).GetByIdAsync(Tenant, plan.Id, CancellationToken.None);

        loaded.ShouldNotBeNull();
        loaded.Id.ShouldBe(plan.Id);
        loaded.TenantId.ShouldBe(Tenant);
        loaded.Name.ShouldBe(plan.Name);
        loaded.Price.ShouldBe(plan.Price);
        loaded.Cycle.ShouldBe(plan.Cycle);
        loaded.TrialDays.ShouldBe(7);
        loaded.IsActive.ShouldBeTrue();
        loaded.CreatedAt.ShouldBe(plan.CreatedAt);   // gravado em UTC, mesmo instante
        loaded.DomainEvents.ShouldBeEmpty();          // carregar não é criar: nenhum PlanCreated
    }

    [Fact(DisplayName = nameof(Plan_GetWithAnotherTenant_ShouldReturnNull))]
    [Trait("Integration", "Repository")]
    public async Task Plan_GetWithAnotherTenant_ShouldReturnNull()
    {
        var plan = TestData.NewPlan(Tenant);
        await SeedAsync(plan);

        await using var dbContext = NewDbContext();
        var loaded = await new PlanRepository(dbContext).GetByIdAsync(TenantId.New(), plan.Id, CancellationToken.None);

        loaded.ShouldBeNull();
    }

    [Fact(DisplayName = nameof(Plan_ChangeTracking_ShouldPersistDeactivation))]
    [Trait("Integration", "Repository")]
    public async Task Plan_ChangeTracking_ShouldPersistDeactivation()
    {
        var plan = TestData.NewPlan(Tenant);
        await SeedAsync(plan);

        await using (var dbContext = NewDbContext())
        {
            var loaded = await new PlanRepository(dbContext).GetByIdAsync(Tenant, plan.Id, CancellationToken.None);
            loaded!.Deactivate(TestData.Now);
            await new UnitOfWork(dbContext, Mapper).CommitAsync(CancellationToken.None);   // sem "Update" explícito
        }

        await using var readContext = NewDbContext();
        var reloaded = await new PlanRepository(readContext).GetByIdAsync(Tenant, plan.Id, CancellationToken.None);
        reloaded!.IsActive.ShouldBeFalse();
    }

    [Fact(DisplayName = nameof(Customer_ExistsWithDocument_ShouldRespectTenant))]
    [Trait("Integration", "Repository")]
    public async Task Customer_ExistsWithDocument_ShouldRespectTenant()
    {
        var customer = TestData.NewCustomer(Tenant, document: "12.ABC.345/01DE-35");
        await SeedAsync(customer);

        await using var dbContext = NewDbContext();
        var repository = new CustomerRepository(dbContext);
        var document = Document.Parse("12ABC34501DE35");

        (await repository.ExistsWithDocumentAsync(Tenant, document, CancellationToken.None)).ShouldBeTrue();
        (await repository.ExistsWithDocumentAsync(TenantId.New(), document, CancellationToken.None)).ShouldBeFalse();
    }

    [Fact(DisplayName = nameof(Subscription_RoundTrip_ShouldKeepDatesStatusAndPrice))]
    [Trait("Integration", "Repository")]
    public async Task Subscription_RoundTrip_ShouldKeepDatesStatusAndPrice()
    {
        var plan = TestData.NewPlan(Tenant, trialDays: 14);
        var customer = TestData.NewCustomer(Tenant);
        var subscription = Subscription.Create(customer, plan, new DateOnly(2026, 1, 31), TestData.Now);
        subscription.Cancel("Cliente pediu", TestData.Now);
        await SeedAsync(plan, customer, subscription);

        await using var dbContext = NewDbContext();
        var loaded = await new SubscriptionRepository(dbContext)
            .GetByIdAsync(Tenant, subscription.Id, CancellationToken.None);

        loaded.ShouldNotBeNull();
        loaded.Status.ShouldBe(SubscriptionStatus.Canceled);
        loaded.StartDate.ShouldBe(new DateOnly(2026, 1, 31));
        loaded.TrialEndsOn.ShouldBe(new DateOnly(2026, 2, 14));
        loaded.BillingAnchor.ShouldBe(new DateOnly(2026, 2, 14));
        loaded.Price.ShouldBe(plan.Price);
        loaded.CancellationReason.ShouldBe("Cliente pediu");
        loaded.CanceledAt.ShouldBe(TestData.Now);
        loaded.LastPaidPeriodIndex.ShouldBe(Subscription.NoPeriodPaid);
    }
}