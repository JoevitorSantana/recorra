using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Contracts.Billing;
using Recorra.Subscriptions.Application.Subscriptions.SuspendForNonPayment;
using Recorra.Subscriptions.Application.Subscriptions.MarkPastDue;
using Recorra.Subscriptions.Application.Subscriptions.RegisterPayment;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.IntegrationEvents.Handlers;

/// <summary>Fatura paga no Billing → pagamento do período registrado na assinatura.</summary>
public sealed class InvoicePaidV1Handler(ISender sender) : IIntegrationEventHandler<InvoicePaidV1>
{
    public Task<Result> Handle(InvoicePaidV1 integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return sender.Send(
            new RegisterSubscriptionPaymentCommand(
                new TenantId(integrationEvent.TenantId),
                new SubscriptionId(integrationEvent.SubscriptionId),
                integrationEvent.PeriodIndex),
            cancellationToken);
    }
}

/// <summary>Fatura vencida no Billing → assinatura inadimplente.</summary>
public sealed class InvoiceOverdueV1Handler(ISender sender) : IIntegrationEventHandler<InvoiceOverdueV1>
{
    public Task<Result> Handle(InvoiceOverdueV1 integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return sender.Send(
            new MarkSubscriptionPastDueCommand(
                new TenantId(integrationEvent.TenantId),
                new SubscriptionId(integrationEvent.SubscriptionId),
                integrationEvent.PeriodIndex),
            cancellationToken);
    }
}

/// <summary>A régua do Billing desistiu → assinatura suspensa.</summary>
public sealed class InvoiceUncollectibleV1Handler(ISender sender) : IIntegrationEventHandler<InvoiceUncollectibleV1>
{
    public Task<Result> Handle(InvoiceUncollectibleV1 integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return sender.Send(
            new SuspendSubscriptionForNonPaymentCommand(
                new TenantId(integrationEvent.TenantId),
                new SubscriptionId(integrationEvent.SubscriptionId),
                integrationEvent.PeriodIndex),
            cancellationToken);
    }
}