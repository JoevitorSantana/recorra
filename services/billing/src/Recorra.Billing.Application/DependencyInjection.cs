using System.Globalization;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Recorra.Billing.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Application.Behaviors;
using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Application.Messaging;

namespace Recorra.Billing.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddBillingApplication(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(BillingPolicies.Default);

        services.AddMediator(assembly);

        services
            .AddPipelineBehavior(typeof(LoggingBehavior<,>))
            .AddPipelineBehavior(typeof(DomainExceptionBehavior<,>))
            .AddPipelineBehavior(typeof(ValidationBehavior<,>))
            .AddPipelineBehavior(typeof(PersistenceConflictBehavior<,>))
            .AddPipelineBehavior(typeof(UnitOfWorkBehavior<,>));

        services.AddValidatorsFromAssembly(assembly, ServiceLifetime.Scoped);
        ValidatorOptions.Global.LanguageManager.Culture = new CultureInfo("pt-BR");

        services.AddSingleton<IIntegrationEventMapper, BillingIntegrationEventMapper>();
        services.AddIntegrationEventHandlers(assembly);

        return services;
    }
}