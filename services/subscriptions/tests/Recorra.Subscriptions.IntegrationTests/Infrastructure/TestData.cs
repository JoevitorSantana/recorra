using Bogus;
using Bogus.Extensions.Brazil;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.IntegrationTests.Infrastructure;

internal static class TestData
{
    /// <summary>Offset -03:00 de propósito: exercita o conversor para UTC.</summary>
    public static readonly DateTimeOffset Now = new(2026, 11, 1, 9, 0, 0, TimeSpan.FromHours(-3));

    public static Plan NewPlan(TenantId tenantId, int trialDays = 0, string name = "Plano Ouro") =>
        Plan.Create(tenantId, name, Money.Of(99.90m), BillingCycle.Monthly, trialDays, Now);

    public static Customer NewCustomer(TenantId tenantId, string? document = null, string? name = null)
    {
        var faker = new Faker("pt_BR");

        return Customer.Register(
            tenantId,
            name ?? faker.Person.FullName,
            Document.Parse(document ?? faker.Person.Cpf()),
            Email.Parse(faker.Internet.Email(provider: "exemplo.com")),
            Now);
    }
}