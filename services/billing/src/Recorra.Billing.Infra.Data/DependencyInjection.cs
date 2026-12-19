using Microsoft.Extensions.DependencyInjection;
using Recorra.Billing.Application.Invoices;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Domain.Schedules;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.Billing.Infra.Data.Queries;
using Recorra.Billing.Infra.Data.Repositories;
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Infrastructure.Persistence;

namespace Recorra.Billing.Infra.Data;

public static class DependencyInjection
{
    public static IServiceCollection AddBillingInfrastructure(this IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddDbContext<BillingDbContext>(options => BillingDbContextOptions.Configure(options, connectionString));

        // Escrita
        services.AddScoped<IBillingScheduleRepository, BillingScheduleRepository>();
        services.AddScoped<IInvoiceRepository, InvoiceRepository>();
        services.AddScoped<IDunningProcessRepository, DunningProcessRepository>();
        services.AddScoped<IUnitOfWork, EfUnitOfWork<BillingDbContext>>();

        // Leitura
        services.AddScoped<IInvoiceQueries, InvoiceQueries>();

        // Jobs: comandos em transação explícita (seção 6.1.5)
        services.AddSingleton<TransactionalCommandRunner<BillingDbContext>>();

        return services;
    }
}