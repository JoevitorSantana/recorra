using Recorra.Billing.Application.Schedules.CreateBillingSchedule;
using Recorra.Billing.Application.Schedules.ScheduleLifecycle;
using Recorra.Billing.Domain.Common;
using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Contracts.Subscriptions;

namespace Recorra.Billing.Application.IntegrationEvents.Handlers;

public sealed class SubscriptionCreatedV1Handler(ISender sender) : IIntegrationEventHandler<SubscriptionCreatedV1>
{
    public Task<Result> Handle(SubscriptionCreatedV1 integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return sender.Send(
            new CreateBillingScheduleCommand(
                new TenantId(integrationEvent.TenantId),
                new SubscriptionId(integrationEvent.SubscriptionId),
                new CustomerId(integrationEvent.CustomerId),
                integrationEvent.PriceAmount,
                integrationEvent.PriceCurrency,
                integrationEvent.Cycle,
                integrationEvent.BillingAnchor),
            cancellationToken);
    }
}

/// <summary>Suspensa por inadimplência: para de emitir faturas novas.</summary>
public sealed class SubscriptionSuspendedV1Handler(ISender sender) : IIntegrationEventHandler<SubscriptionSuspendedV1>
{
    public Task<Result> Handle(SubscriptionSuspendedV1 integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return sender.Send(
            new PauseBillingScheduleCommand(
                new TenantId(integrationEvent.TenantId), new SubscriptionId(integrationEvent.SubscriptionId)),
            cancellationToken);
    }
}

public sealed class SubscriptionReactivatedV1Handler(ISender sender) : IIntegrationEventHandler<SubscriptionReactivatedV1>
{
    public Task<Result> Handle(SubscriptionReactivatedV1 integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return sender.Send(
            new ResumeBillingScheduleCommand(
                new TenantId(integrationEvent.TenantId), new SubscriptionId(integrationEvent.SubscriptionId)),
            cancellationToken);
    }
}

public sealed class SubscriptionCanceledV1Handler(ISender sender) : IIntegrationEventHandler<SubscriptionCanceledV1>
{
    public Task<Result> Handle(SubscriptionCanceledV1 integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return sender.Send(
            new EndBillingScheduleCommand(
                new TenantId(integrationEvent.TenantId), new SubscriptionId(integrationEvent.SubscriptionId)),
            cancellationToken);
    }
}