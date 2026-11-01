using Microsoft.Extensions.DependencyInjection;
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.Subscriptions.Application.Customers;
using Recorra.Subscriptions.Application.Plans;
using Recorra.Subscriptions.Application.Subscriptions;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.Infra.Data.Idempotency;
using Recorra.Subscriptions.Infra.Data.Persistence;
using Recorra.Subscriptions.Infra.Data.Queries;
using Recorra.Subscriptions.Infra.Data.Repositories;

namespace Recorra.Subscriptions.Infra.Data;

public static class DependencyInjection
{
    public static IServiceCollection AddSubscriptionsInfrastructure(
        this IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddDbContext<SubscriptionsDbContext>(options =>
            SubscriptionsDbContextOptions.Configure(options, connectionString));

        // Escrita
        services.AddScoped<IPlanRepository, PlanRepository>();
        services.AddScoped<ICustomerRepository, CustomerRepository>();
        services.AddScoped<ISubscriptionRepository, SubscriptionRepository>();
        services.AddScoped<ICustomerQueries, CustomerQueries>();
        services.AddScoped<IIdempotencyStore, PostgresIdempotencyStore>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();

        // Leitura
        services.AddScoped<IPlanQueries, PlanQueries>();
        services.AddScoped<ISubscriptionQueries, SubscriptionQueries>();

        return services;
    }
}