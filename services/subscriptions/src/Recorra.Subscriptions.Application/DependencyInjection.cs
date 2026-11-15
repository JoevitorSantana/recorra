using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Recorra.BuildingBlocks.Application.Behaviors;
using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.Subscriptions.Application.IntegrationEvents;

namespace Recorra.Subscriptions.Application;
public static class DependencyInjection
{
    public static IServiceCollection AddSubscriptionsApplication(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        // TryAdd: os testes (e a Parte 4) podem registrar outro relógio antes.
        services.TryAddSingleton(TimeProvider.System);

        services.AddMediator(assembly);

        // Ordem = de fora para dentro (seção 2.4.6).
        services
            .AddPipelineBehavior(typeof(LoggingBehavior<,>))
            .AddPipelineBehavior(typeof(DomainExceptionBehavior<,>))
            .AddPipelineBehavior(typeof(ValidationBehavior<,>))
            .AddPipelineBehavior(typeof(PersistenceConflictBehavior<,>))
            .AddPipelineBehavior(typeof(UnitOfWorkBehavior<,>));

        services.AddValidatorsFromAssembly(assembly, ServiceLifetime.Scoped);

        services.AddSingleton<IIntegrationEventMapper, SubscriptionsIntegrationEventMapper>();
        services.AddIntegrationEventHandlers(assembly);

        // Mensagens padrão do FluentValidation em português.
        ValidatorOptions.Global.LanguageManager.Culture = new CultureInfo("pt-BR");

        return services;
    }
}