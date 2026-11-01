using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Application.Messaging;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.BuildingBlocks.Application.Time;
using Recorra.Subscriptions.Application.Customers;
using Recorra.Subscriptions.Application.Plans;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Application.Subscriptions.CreateSubscription;

public sealed class CreateSubscriptionCommandHandler(
    IPlanRepository planRepository,
    ICustomerRepository customerRepository,
    ISubscriptionRepository subscriptionRepository,
    TimeProvider timeProvider)
    : ICommandHandler<CreateSubscriptionCommand, SubscriptionResponse>
{
    public async Task<Result<SubscriptionResponse>> Handle(
        CreateSubscriptionCommand command, CancellationToken cancellationToken)
    {
        var plan = await planRepository.GetByIdAsync(command.TenantId, command.PlanId, cancellationToken);
        if (plan is null)
            return PlanErrors.NotFound(command.PlanId);

        var customer = await customerRepository.GetByIdAsync(command.TenantId, command.CustomerId, cancellationToken);
        if (customer is null)
            return CustomerErrors.NotFound(command.CustomerId);

        var startDate = command.StartDate ?? timeProvider.GetBusinessToday();

        // Plano inativo? O domínio lança DomainException; o pipeline converte em BusinessRule.
        var subscription = Subscription.Create(customer, plan, startDate, timeProvider.GetUtcNow());

        await subscriptionRepository.AddAsync(subscription, cancellationToken);

        return SubscriptionResponse.FromDomain(subscription);
    }
}