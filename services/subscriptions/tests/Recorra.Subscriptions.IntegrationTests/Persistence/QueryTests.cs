using Recorra.BuildingBlocks.Application.Pagination;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.Infra.Data.Queries;
using Recorra.Subscriptions.IntegrationTests.Infrastructure;

namespace Recorra.Subscriptions.IntegrationTests.Persistence;

[Collection(nameof(PostgresCollection))]
public class QueryTests(PostgresFixture fixture) : DatabaseTestBase(fixture)
{
    [Fact(DisplayName = nameof(PlanQueries_GetById_ShouldProjectResponse))]
    [Trait("Integration", "Queries")]
    public async Task PlanQueries_GetById_ShouldProjectResponse()
    {
        var plan = TestData.NewPlan(Tenant, trialDays: 3, name: "Plano Prata");
        await SeedAsync(plan);

        await using var dbContext = NewDbContext();
        var response = await new PlanQueries(dbContext).GetByIdAsync(Tenant, plan.Id, CancellationToken.None);

        response.ShouldNotBeNull();
        response.Id.ShouldBe(plan.Id.Value);
        response.Name.ShouldBe("Plano Prata");
        response.Price.ShouldBe(99.90m);
        response.Currency.ShouldBe("BRL");
        response.TrialDays.ShouldBe(3);
    }

    [Fact(DisplayName = nameof(SubscriptionQueries_List_ShouldJoinFilterAndPaginate))]
    [Trait("Integration", "Queries")]
    public async Task SubscriptionQueries_List_ShouldJoinFilterAndPaginate()
    {
        var plan = TestData.NewPlan(Tenant, name: "Plano Bronze");
        var customers = Enumerable.Range(1, 3)
            .Select(i => TestData.NewCustomer(Tenant, name: $"Cliente {i}"))
            .ToList();

        // 3 assinaturas: 2 inadimplentes e 1 ativa, criadas em instantes diferentes.
        var subscriptions = customers
            .Select((customer, i) => Subscription.Create(customer, plan, new DateOnly(2026, 11, 1), TestData.Now.AddMinutes(i)))
            .ToList();
        subscriptions[0].MarkPastDue(0, TestData.Now);
        subscriptions[2].MarkPastDue(0, TestData.Now);

        await SeedAsync([plan, .. customers, .. subscriptions]);

        await using var dbContext = NewDbContext();
        var queries = new SubscriptionQueries(dbContext);

        var firstPage = await queries.ListAsync(
            Tenant, SubscriptionStatus.PastDue, new PageRequest(1, 1), CancellationToken.None);
        var secondPage = await queries.ListAsync(
            Tenant, SubscriptionStatus.PastDue, new PageRequest(2, 1), CancellationToken.None);

        firstPage.TotalItems.ShouldBe(2);
        firstPage.TotalPages.ShouldBe(2);

        // Mais recente primeiro: a assinatura 2 (criada em Now+2min), depois a 0.
        firstPage.Items.Single().CustomerName.ShouldBe("Cliente 3");
        secondPage.Items.Single().CustomerName.ShouldBe("Cliente 1");
        firstPage.Items.Single().PlanName.ShouldBe("Plano Bronze");
    }

    [Fact(DisplayName = nameof(SubscriptionQueries_List_ShouldNotLeakOtherTenants))]
    [Trait("Integration", "Queries")]
    public async Task SubscriptionQueries_List_ShouldNotLeakOtherTenants()
    {
        var otherTenant = TenantId.New();
        var plan = TestData.NewPlan(otherTenant);
        var customer = TestData.NewCustomer(otherTenant);
        await SeedAsync(plan, customer, Subscription.Create(customer, plan, new DateOnly(2026, 11, 1), TestData.Now));

        await using var dbContext = NewDbContext();
        var page = await new SubscriptionQueries(dbContext)
            .ListAsync(Tenant, null, new PageRequest(1, 20), CancellationToken.None);

        page.TotalItems.ShouldBe(0);
        page.Items.ShouldBeEmpty();
    }
}